use super::*;

fn synthetic_password(public_b: Vec<u8>) -> tl::types::account::Password {
    // RFC 3526 group 14. This is a public fixture prime, separate from any account.
    let prime = hex::decode(concat!(
        "FFFFFFFFFFFFFFFFC90FDAA22168C234C4C6628B80DC1CD1",
        "29024E088A67CC74020BBEA63B139B22514A08798E3404DD",
        "EF9519B3CD3A431B302B0A6DF25F14374FE1356D6D51C245",
        "E485B576625E7EC6F44C42E9A637ED6B0BFF5CB6F406B7ED",
        "EE386BFB5A899FA5AE9F24117C4B1FE649286651ECE45B3D",
        "C2007CB8A163BF0598DA48361C55D39A69163FA8FD24CF5F",
        "83655D23DCA3AD961C62F356208552BB9ED529077096966D",
        "670C354E4ABC9804F1746C08CA18217C32905E462E36CE3B",
        "E39E772C180E86039B2783A2EC07A28FB5C55DF06F4C52C9",
        "DE2BCBF6955817183995497CEA956AE515D2261898FA0510",
        "15728E5A8AACAA68FFFFFFFFFFFFFFFF",
    ))
    .expect("public fixture group");
    tl::types::account::Password {
        has_recovery: false,
        has_secure_values: false,
        has_password: true,
        current_algo: Some(
            tl::types::PasswordKdfAlgoSha256Sha256Pbkdf2Hmacsha512iter100000Sha256ModPow {
                p: prime,
                g: 2,
                salt1: b"fixture-a".to_vec(),
                salt2: b"fixture-b".to_vec(),
            }
            .into(),
        ),
        srp_b: Some(public_b),
        srp_id: Some(3),
        hint: None,
        new_algo: tl::enums::PasswordKdfAlgo::Unknown,
        new_secure_algo: tl::enums::SecurePasswordKdfAlgo::Unknown,
        secure_random: Vec::new(),
        email_unconfirmed_pattern: None,
        pending_reset_date: None,
        login_email_pattern: None,
    }
}

#[test]
fn emits_a_typed_srp_proof_and_rejects_out_of_range_public_values() {
    let response = password_proof(
        synthetic_password(vec![0x63; 256]),
        Zeroizing::new("offline fixture".into()),
    )
    .expect("typed password proof");
    let tl::enums::InputCheckPasswordSrp::Srp(proof) = response.password else {
        panic!("expected the SRP proof variant");
    };
    assert_eq!((proof.srp_id, proof.a.len(), proof.m1.len()), (3, 256, 32));

    let rejected = password_proof(
        synthetic_password(vec![1]),
        Zeroizing::new("offline fixture".into()),
    );
    assert!(matches!(rejected, Err(Problem::UnsupportedChallenge)));
}

#[test]
fn exposes_the_supported_delivery_and_authoritative_resend_delay() {
    let before = now();
    let prompt = code_prompt(
        tl::types::auth::SentCodeTypeApp { length: 5 }.into(),
        Some(tl::enums::auth::CodeType::Sms),
        Some(27),
    )
    .expect("supported code");
    assert_eq!(
        (prompt.delivery, prompt.digits, prompt.next_delivery),
        (Delivery::Telegram, 5, Some(Delivery::Sms))
    );
    assert!(
        prompt
            .resend_at
            .is_some_and(|time| (before + 27..=now() + 27).contains(&time))
    );
    assert!(matches!(
        code_prompt(
            tl::types::auth::SentCodeTypeApp { length: 0 }.into(),
            None,
            None
        ),
        Err(Problem::UnsupportedChallenge)
    ));
}
