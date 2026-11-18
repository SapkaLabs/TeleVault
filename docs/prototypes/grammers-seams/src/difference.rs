use std::error::Error;

use grammers_session::{
    types::{ChannelState, UpdatesState},
    updates::MessageBoxes,
};
use grammers_tl_types as tl;
use tl::{Deserializable, Serializable};

// Feed a valid synthetic channel snapshot to the public difference processor.
// Observe which parts of that snapshot a downstream batch consumer can see.
pub fn run() -> Result<(), Box<dyn Error>> {
    for (response, end_pts) in [
        (
            tl::enums::updates::Difference::Empty(tl::types::updates::DifferenceEmpty {
                date: 100,
                seq: 5,
            }),
            40,
        ),
        (
            tl::enums::updates::Difference::TooLong(tl::types::updates::DifferenceTooLong {
                pts: 70,
            }),
            70,
        ),
    ] {
        let mut boxes = MessageBoxes::load(UpdatesState {
            pts: 40,
            qts: 0,
            date: 100,
            seq: 5,
            channels: vec![],
        });
        assert_eq!(
            boxes.get_difference().ok_or("missing account request")?.pts,
            40
        );
        assert!(boxes.apply_difference(response).0.is_empty());
        assert_eq!(boxes.session_state().pts, end_pts);
    }
    println!(
        "account recovery: Empty and TooLong both returned 0 items; resumed positions were 40 and 70"
    );
    let channel_id = 18;
    let peer = tl::enums::Peer::Channel(tl::types::PeerChannel { channel_id });
    let mut fields = Vec::new();
    let mut append = |bytes: &[u8]| fields.extend_from_slice(bytes);
    0u32.serialize(&mut append); // no optional Message fields
    0u32.serialize(&mut append);
    123i32.serialize(&mut append);
    peer.serialize(&mut append);
    100i32.serialize(&mut append);
    "captured channel snapshot"
        .to_string()
        .serialize(&mut append);
    let message = tl::types::Message::from_bytes(&fields)?;
    let dialog = tl::types::Dialog {
        pinned: false,
        unread_mark: false,
        view_forum_as_messages: false,
        peer,
        top_message: 123,
        read_inbox_max_id: 0,
        read_outbox_max_id: 0,
        unread_count: 0,
        unread_mentions_count: 0,
        unread_reactions_count: 0,
        unread_poll_votes_count: 0,
        notify_settings: tl::types::PeerNotifySettings::from_bytes(&0u32.to_le_bytes())?.into(),
        pts: Some(70),
        draft: None,
        folder_id: None,
        ttl_period: None,
    };
    let reply = tl::types::updates::ChannelDifferenceTooLong {
        r#final: true,
        timeout: None,
        dialog: dialog.into(),
        messages: vec![message.into()],
        chats: vec![],
        users: vec![],
    };
    let previous = UpdatesState {
        pts: 0,
        qts: 0,
        date: 100,
        seq: 0,
        channels: vec![ChannelState {
            id: channel_id,
            pts: 40,
        }],
    };
    let mut boxes = MessageBoxes::load(previous);
    let request = boxes
        .get_channel_difference()
        .ok_or("missing catch-up request")?;
    assert_eq!(request.pts, 40);
    assert_eq!(reply.messages.len(), 1);
    let (items, _, _) = boxes.apply_channel_difference(reply.into());
    let channels = boxes.session_state().channels;
    assert!(items.is_empty());
    assert_eq!((channels[0].id, channels[0].pts), (18, 70));
    println!(
        "channel recovery: raw too-long reply held 1 snapshot message; normalized batch held 0 updates; channel position moved from 40 to 70"
    );
    Ok(())
}
