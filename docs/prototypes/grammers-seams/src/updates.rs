use grammers_client::Client;
use grammers_mtsender::{SenderPool, UpdatesReceiver};
use grammers_session::Session;
use grammers_session::storages::MemorySession;
use grammers_session::types::UpdatesState;
use grammers_session::updates::{MessageBox, MessageBoxes, State, UpdatesLike};
use grammers_tl_types as tl;

use std::{error::Error, fs, io, path::Path, process::Command, sync::Arc};
use tl::{Deserializable, Serializable};
use tokio::sync::mpsc;

type Result<T> = std::result::Result<T, Box<dyn Error>>;
const PEER: i64 = 7;
const MESSAGE: i32 = 123;
const DATE: i32 = 123_456;
const CHILD: &str = "TELEVAULT_SEAMS_UPDATES_CUT";
const CUT_PATH: &str = "TELEVAULT_SEAMS_UPDATES_SNAPSHOT";

fn message(id: i32, text: &str) -> tl::enums::Message {
    // Construct the mandatory TL fields with all optional flags off. The pinned
    // generated decoder checks this fixture against its actual Message schema.
    let mut fields = Vec::new();
    let mut sink = |bytes: &[u8]| fields.extend_from_slice(bytes);
    0u32.serialize(&mut sink);
    0u32.serialize(&mut sink);
    id.serialize(&mut sink);
    tl::enums::Peer::User(tl::types::PeerUser { user_id: PEER }).serialize(&mut sink);
    DATE.serialize(&mut sink);
    text.to_owned().serialize(&mut sink);
    tl::types::Message::from_bytes(&fields).unwrap().into()
}

fn edit(pts: i32, text: &str) -> tl::enums::Update {
    tl::types::UpdateEditMessage {
        message: message(MESSAGE, text),
        pts,
        pts_count: 1,
    }
    .into()
}

fn batch(seq: i32, updates: Vec<tl::enums::Update>) -> UpdatesLike {
    let envelope: tl::enums::Updates = tl::types::Updates {
        updates,
        users: vec![],
        chats: vec![],
        date: DATE,
        seq,
    }
    .into();
    UpdatesLike::from_bytes(&envelope.to_bytes()).unwrap()
}

fn edits() -> UpdatesLike {
    batch(2, vec![edit(11, "A"), edit(12, "B"), edit(13, "A")])
}

fn make_feed() -> mpsc::Receiver<UpdatesLike> {
    let (tx, rx) = mpsc::channel(2);
    tx.try_send(batch(1, vec![edit(10, "baseline")])).unwrap();
    tx.try_send(edits()).unwrap();
    rx
}

fn common_pts(state: &State) -> i32 {
    match state.message_box {
        Some(MessageBox::Common { pts }) => pts,
        _ => panic!("fixture requires an account-wide update"),
    }
}

#[derive(serde::Serialize, serde::Deserialize)]
struct Snapshot {
    workspace: String,
    account: String,
    generation: u32,
    prior_or_complete: UpdatesState,
    // Ordered durable intake. Row identity here is (snapshot id, ordinal).
    // Each blob is a boxed TL Update, separate from the source position.
    updates: Vec<Vec<u8>>,
}

async fn write_cut(cut: &str, path: &Path) -> Result<()> {
    let session = Arc::new(MemorySession::default());
    let pool = SenderPool::new(session.clone(), 1);
    // Destroy every network handle's receiver. Any unexpected RPC fails closed.
    drop(pool.runner);
    let (checkpoint, admitted) = match cut {
        "first" => {
            let client = Client::new(pool.handle);
            let mut stream = client
                .stream_updates(make_feed(), Default::default())
                .await
                .map_err(io::Error::other)?;
            let (baseline, state, _) = stream.next_raw().await?;
            assert_eq!(common_pts(&state), 10);
            stream.sync_update_state().await.map_err(io::Error::other)?;
            let baseline_state = session.updates_state().await?;

            let (first, state, _) = stream.next_raw().await?;
            assert_eq!((common_pts(&state), state.seq), (11, 2));
            stream.sync_update_state().await.map_err(io::Error::other)?;
            let ahead = session.updates_state().await?;
            assert_eq!((ahead.pts, ahead.seq), (13, 2));
            println!(
                "updates first cut: first returned pts 11/seq 2; SDK sync already pts 13/seq 2"
            );
            // The archive can admit the first row yet keep the previous complete
            // batch checkpoint. This avoids skipping siblings on catch-up.
            (baseline_state, vec![baseline.to_bytes(), first.to_bytes()])
        }
        "full" => {
            let mut rx = UpdatesReceiver::create(
                pool.handle.thin,
                pool.handle.session,
                make_feed(),
                Default::default(),
            )
            .await
            .map_err(io::Error::other)?;
            let (baseline, _, _) = rx.next().await?;
            assert_eq!(baseline.len(), 1);
            let (batch, _, _) = rx.next().await?;
            assert_eq!(
                batch
                    .iter()
                    .map(|(_, s)| (common_pts(s), s.seq))
                    .collect::<Vec<_>>(),
                vec![(11, 2), (12, 2), (13, 2)]
            );
            // MemorySession is the isolated staging destination for this call.
            // The one synthetic durable record holds both progress and all rows.
            rx.sync_update_state().await.map_err(io::Error::other)?;
            (
                session.updates_state().await?,
                baseline
                    .into_iter()
                    .chain(batch)
                    .map(|(u, _)| u.to_bytes())
                    .collect(),
            )
        }
        _ => return Err("unsupported fixture cut".into()),
    };
    let mut file = fs::File::create_new(path)?;
    serde_json::to_writer(
        &mut file,
        &Snapshot {
            workspace: "synthetic-workspace".into(),
            account: "synthetic-account".into(),
            generation: 1,
            prior_or_complete: checkpoint,
            updates: admitted,
        },
    )?;
    file.sync_all()?;
    // Simulate loss of all process memory after a completed flush.
    std::process::exit(0)
}

fn inspect_restart(path: &Path, expected_pts: i32, expected_count: usize) -> Result<()> {
    let saved: Snapshot = serde_json::from_reader(fs::File::open(path)?)?;
    assert_eq!(
        (&*saved.workspace, &*saved.account, saved.generation),
        ("synthetic-workspace", "synthetic-account", 1)
    );
    let mut boxes = MessageBoxes::load(saved.prior_or_complete);
    let recovery = boxes.get_difference().expect("new owner needs catch-up");
    assert_eq!(recovery.pts, expected_pts);
    let mut seen = std::collections::BTreeMap::new();
    let mut applied_inputs = std::collections::BTreeSet::new();
    // Replay the same durable intake twice. The enclosing file fixes the
    // workspace/account and batch identity, so ordinals are local to that batch.
    for (ordinal, raw) in saved
        .updates
        .iter()
        .enumerate()
        .chain(saved.updates.iter().enumerate())
    {
        if !applied_inputs.insert(ordinal) {
            continue;
        }
        let tl::enums::Update::EditMessage(edit) = tl::enums::Update::from_bytes(raw)? else {
            return Err("expected an edit in durable intake".into());
        };
        let tl::enums::Message::Message(m) = edit.message else {
            return Err("expected text".into());
        };
        assert!(matches!(m.peer_id, tl::enums::Peer::User(ref u) if u.user_id == PEER));
        assert_eq!(m.id, MESSAGE);
        seen.insert(edit.pts, m.message);
    }
    assert_eq!(seen.len(), expected_count);
    // Synthetic reply permits the real MessageBoxes to leave catch-up mode.
    // The envelope delivered afterwards represents conditional redelivery only.
    let seq = if expected_pts == 10 { 1 } else { 2 };
    boxes.apply_difference(tl::types::updates::DifferenceEmpty { date: DATE, seq }.into());
    let (replayed, _, _) = boxes
        .process_updates(edits())
        .expect("contiguous synthetic batch");
    assert_eq!(replayed.len(), if expected_pts == 10 { 3 } else { 0 });
    for (raw, state) in replayed {
        let tl::enums::Update::EditMessage(edit) = raw else {
            return Err("expected edit".into());
        };
        let tl::enums::Message::Message(m) = edit.message else {
            return Err("expected text".into());
        };
        assert_eq!(edit.pts, common_pts(&state));
        if let Some(previous) = seen.insert(edit.pts, m.message.clone()) {
            assert_eq!(previous, m.message); // identical scoped source evidence
        }
    }
    assert_eq!(
        seen.values().map(String::as_str).collect::<Vec<_>>(),
        ["baseline", "A", "B", "A"]
    );
    println!(
        "updates restart: {expected_count} retained rows, GetDifference.pts={expected_pts}, four distinct scoped transitions after synthetic redelivery"
    );
    Ok(())
}

fn identity_cases() -> Result<()> {
    let mut boxes = MessageBoxes::new();
    let common: tl::enums::Update = tl::types::UpdateDeleteMessages {
        messages: vec![MESSAGE],
        pts: 20,
        pts_count: 1,
    }
    .into();
    let channel: tl::enums::Update = tl::types::UpdateDeleteChannelMessages {
        channel_id: 8,
        messages: vec![MESSAGE],
        pts: 20,
        pts_count: 1,
    }
    .into();
    let (results, _, _) = boxes
        .process_updates(batch(1, vec![common, channel]))
        .unwrap();
    let mut unresolved = Vec::new();
    let mut deleted_channels = Vec::new();
    for (u, s) in results {
        match (u, s.message_box) {
            (tl::enums::Update::DeleteMessages(u), Some(MessageBox::Common { pts: 20 })) => {
                unresolved.extend(u.messages)
            } // No proven target peer in this fixture.
            (
                tl::enums::Update::DeleteChannelMessages(u),
                Some(MessageBox::Channel {
                    channel_id,
                    pts: 20,
                }),
            ) => {
                assert_eq!(u.channel_id, channel_id);
                deleted_channels.extend(u.messages.into_iter().map(|id| (channel_id, id)));
            }
            _ => return Err("unexpected scope".into()),
        }
    }
    assert_eq!(unresolved, [MESSAGE]);
    assert_eq!(deleted_channels, [(8, MESSAGE)]);
    // A history row contains a peer/message/time and no live envelope position.
    let response: tl::enums::messages::Messages = tl::types::messages::Messages {
        messages: vec![message(MESSAGE, "historical candidate")],
        topics: vec![],
        chats: vec![],
        users: vec![],
    }
    .into();
    let tl::enums::messages::Messages::Messages(history) =
        tl::enums::messages::Messages::from_bytes(&response.to_bytes())?
    else {
        unreachable!()
    };
    let tl::enums::Message::Message(older) = &history.messages[0] else {
        unreachable!()
    };
    let (live, _, _) = boxes
        .process_updates(batch(2, vec![edit(21, "A")]))
        .unwrap();
    let (tl::enums::Update::EditMessage(latest), state) = &live[0] else {
        unreachable!()
    };
    let tl::enums::Message::Message(latest) = &latest.message else {
        unreachable!()
    };
    assert_eq!(
        (latest.id, &latest.peer_id, latest.date),
        (older.id, &older.peer_id, older.date)
    );
    assert_eq!(common_pts(state), 21);
    assert_eq!(older.edit_date, None);
    let current = latest.message.as_str();
    let mut candidates = Vec::new();
    if older.message != current {
        candidates.push(&older.message);
    }
    assert_eq!((current, candidates.len()), ("A", 1));
    println!(
        "updates identity: common deletion unresolved; channel 8 scoped; incomparable history retained beside current A"
    );
    Ok(())
}

fn difference_cases() {
    let baseline = UpdatesState {
        pts: 10,
        qts: 0,
        date: DATE,
        seq: 1,
        channels: vec![],
    };
    let mut boxes = MessageBoxes::load(baseline);
    let response = tl::types::updates::Difference {
        new_messages: vec![message(1, "one"), message(2, "two")],
        new_encrypted_messages: vec![],
        other_updates: vec![],
        chats: vec![],
        users: vec![],
        state: tl::types::updates::State {
            pts: 20,
            qts: 0,
            date: DATE,
            seq: 2,
            unread_count: 0,
        }
        .into(),
    };
    let (updates, _, _) = boxes.apply_difference(response.into());
    assert_eq!(updates.len(), 2);
    for (u, s) in updates {
        let tl::enums::Update::NewMessage(m) = u else {
            panic!("expected difference message")
        };
        assert_eq!((m.pts, m.pts_count, common_pts(&s)), (0, 0, 20));
    }

    println!("updates difference: two distinct messages shared endpoint pts 20");
}

pub fn run() -> Result<()> {
    if let Ok(cut) = std::env::var(CHILD) {
        let dir = std::env::var_os(CUT_PATH).ok_or("missing synthetic snapshot path")?;
        let runtime = tokio::runtime::Builder::new_current_thread()
            .enable_time()
            .build()?;
        return runtime.block_on(write_cut(&cut, Path::new(&dir)));
    }
    let stamp = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)?
        .as_nanos();
    let scratch =
        std::env::temp_dir().join(format!("televault-updates-{}-{stamp}", std::process::id()));
    fs::create_dir(&scratch)?;
    for (cut, pts, count) in [("first", 10, 2), ("full", 13, 4)] {
        let path = scratch.join(format!("{cut}.json"));
        let status = Command::new(std::env::current_exe()?)
            .arg("updates")
            .env(CHILD, cut)
            .env(CUT_PATH, &path)
            .status()?;
        if !status.success() {
            return Err(format!("fixture child failed at {cut}").into());
        }
        inspect_restart(&path, pts, count)?;
        fs::remove_file(path)?;
    }
    fs::remove_dir(scratch)?;
    identity_cases()?;
    difference_cases();
    Ok(())
}
