//! Offline login exchange. The generated request's Return type selects the real TL decoder.
use grammers_crypto::two_factor_auth::{calculate_2fa, check_p_and_g};
use grammers_mtsender::RpcError;
use grammers_tl_types::{self as tl, Deserializable, RemoteCall, Serializable};
use std::error::Error;
use tl::{enums::auth as reply, functions::auth as request, types::auth as fixture};

fn exchange<R>(request: &R, response: R::Return) -> Result<R::Return, Box<dyn Error>>
where
    R: RemoteCall,
    R::Return: Serializable,
{
    assert!(!request.to_bytes().is_empty());
    Ok(R::Return::from_bytes(&response.to_bytes())?)
}

enum Step {
    Code(fixture::SentCode),
    VerifyIdentity,
    QuarantineAndRevoke,
    Unsupported,
}

#[derive(Clone, Copy, PartialEq)]
struct Attempt {
    workspace: u64,
    account: u64,
    generation: u64,
}

fn on_auth(value: reply::Authorization, issued: Attempt, active: Option<Attempt>) -> Step {
    match value {
        reply::Authorization::Authorization(_) if active == Some(issued) => Step::VerifyIdentity,
        reply::Authorization::Authorization(_) => Step::QuarantineAndRevoke,
        reply::Authorization::SignUpRequired(_) => Step::Unsupported,
    }
}

fn on_sent(value: reply::SentCode, issued: Attempt, active: Option<Attempt>) -> Option<Step> {
    match value {
        reply::SentCode::Success(value) => Some(on_auth(value.authorization, issued, active)),
        _ if active != Some(issued) => None,
        reply::SentCode::PaymentRequired(_) => Some(Step::Unsupported),
        reply::SentCode::Code(value) => match value.r#type {
            reply::SentCodeType::App(_) | reply::SentCodeType::Sms(_) => Some(Step::Code(value)),
            _ => Some(Step::Unsupported),
        },
    }
}

fn auth_reply() -> reply::Authorization {
    fixture::Authorization {
        setup_password_required: false,
        otherwise_relogin_days: None,
        tmp_sessions: None,
        future_auth_token: None,
        user: tl::types::UserEmpty { id: 17 }.into(),
    }
    .into()
}

fn rpc(name: &str, code: i32) -> RpcError {
    tl::types::RpcError {
        error_code: code,
        error_message: name.into(),
    }
    .into()
}

// Public 2048-bit MODP group 14 (RFC 3526, section 3), used only for this fixture.
fn group_prime() -> Result<Vec<u8>, std::num::ParseIntError> {
    const HEX: &str = concat!(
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
    );
    (0..HEX.len())
        .step_by(2)
        .map(|i| u8::from_str_radix(&HEX[i..i + 2], 16))
        .collect()
}

// Narrow constructive experiment: only the fixed fixture group and public value enter the helper.
fn password_proof(
    info: tl::types::account::Password,
) -> Result<request::CheckPassword, Box<dyn Error>> {
    let Some(tl::enums::PasswordKdfAlgo::Sha256Sha256Pbkdf2Hmacsha512iter100000Sha256ModPow(algo)) =
        info.current_algo
    else {
        return Err("unsupported password algorithm".into());
    };
    let srp_id = info.srp_id.ok_or("missing challenge id")?;
    let b = info.srp_b.ok_or("missing public value")?;
    if algo.p != group_prime()?
        || algo.g != 2
        || b != vec![0x67; 256]
        || !check_p_and_g(&algo.p, &algo.g)
    {
        return Err("outside fixed probe parameters".into());
    }
    let mut secret = vec![0u8; 256];
    getrandom::fill(&mut secret).map_err(|_| "local entropy unavailable")?;
    let (proof, public_a) = calculate_2fa(
        &algo.salt1,
        &algo.salt2,
        &algo.p,
        &algo.g,
        b,
        secret,
        b"synthetic only",
    );
    Ok(request::CheckPassword {
        password: tl::types::InputCheckPasswordSrp {
            srp_id,
            a: public_a.to_vec(),
            m1: proof.to_vec(),
        }
        .into(),
    })
}

fn password_info() -> Result<tl::types::account::Password, Box<dyn Error>> {
    Ok(tl::types::account::Password {
        has_recovery: false,
        has_secure_values: false,
        has_password: true,
        current_algo: Some(
            tl::types::PasswordKdfAlgoSha256Sha256Pbkdf2Hmacsha512iter100000Sha256ModPow {
                p: group_prime()?,
                g: 2,
                salt1: b"demo-one".to_vec(),
                salt2: b"demo-two".to_vec(),
            }
            .into(),
        ),
        srp_b: Some(vec![0x67; 256]),
        srp_id: Some(19),
        hint: None,
        new_algo: tl::enums::PasswordKdfAlgo::Unknown,
        new_secure_algo: tl::enums::SecurePasswordKdfAlgo::Unknown,
        secure_random: vec![],
        email_unconfirmed_pattern: None,
        pending_reset_date: None,
        login_email_pattern: None,
    })
}

pub fn run() -> Result<(), Box<dyn Error>> {
    let attempt = Attempt {
        workspace: 1,
        account: 2,
        generation: 3,
    };
    let active = Some(attempt);
    let send = request::SendCode {
        phone_number: "demo-phone".into(),
        api_id: 1,
        api_hash: "demo-registration".into(),
        settings: tl::types::CodeSettings {
            allow_flashcall: false,
            current_number: false,
            allow_app_hash: false,
            allow_missed_call: false,
            allow_firebase: false,
            unknown_number: false,
            logout_tokens: None,
            token: None,
            app_sandbox: None,
        }
        .into(),
    };
    let code = |delivery, hash: &str, next_type, timeout| {
        fixture::SentCode {
            r#type: delivery,
            phone_code_hash: hash.into(),
            next_type,
            timeout,
        }
        .into()
    };
    let initial = exchange(
        &send,
        code(
            fixture::SentCodeTypeApp { length: 5 }.into(),
            "demo-first",
            Some(reply::CodeType::Sms),
            Some(27),
        ),
    )?;
    let Some(Step::Code(first)) = on_sent(initial, attempt, active) else {
        return Err("missing app challenge".into());
    };
    assert!(matches!(first.r#type, reply::SentCodeType::App(t) if t.length == 5));
    assert!(matches!(first.next_type, Some(reply::CodeType::Sms)));
    assert_eq!(first.timeout, Some(27));
    let resend = request::ResendCode {
        phone_number: send.phone_number.clone(),
        phone_code_hash: first.phone_code_hash,
        reason: None,
    };
    let resent = exchange(
        &resend,
        code(
            fixture::SentCodeTypeSms { length: 6 }.into(),
            "demo-replacement",
            None,
            None,
        ),
    )?;
    let Some(Step::Code(last)) = on_sent(resent, attempt, active) else {
        return Err("missing resend challenge".into());
    };
    assert!(matches!(last.r#type, reply::SentCodeType::Sms(t) if t.length == 6));
    assert!(last.next_type.is_none() && last.timeout.is_none());
    assert_eq!(last.phone_code_hash, "demo-replacement");
    let sign_in = request::SignIn {
        phone_number: send.phone_number.clone(),
        phone_code_hash: last.phone_code_hash.clone(),
        phone_code: Some("demo-code".into()),
        email_verification: None,
    };
    assert!(matches!(
        on_auth(exchange(&sign_in, auth_reply())?, attempt, active),
        Step::VerifyIdentity
    ));
    let signup = fixture::AuthorizationSignUpRequired {
        terms_of_service: None,
    }
    .into();
    assert!(matches!(
        on_auth(exchange(&sign_in, signup)?, attempt, active),
        Step::Unsupported
    ));
    let email = fixture::SentCodeTypeSetUpEmailRequired {
        apple_signin_allowed: false,
        google_signin_allowed: false,
    };
    assert!(matches!(
        on_sent(
            exchange(&send, code(email.into(), "demo-email", None, None))?,
            attempt,
            active
        ),
        Some(Step::Unsupported)
    ));
    let payment = fixture::SentCodePaymentRequired {
        store_product: "demo".into(),
        phone_code_hash: "demo-payment".into(),
        support_email_address: "example@example.invalid".into(),
        support_email_subject: "demo".into(),
        premium_days: 1,
        currency: "USD".into(),
        amount: 1,
    }
    .into();
    assert!(matches!(
        on_sent(exchange(&send, payment)?, attempt, active),
        Some(Step::Unsupported)
    ));

    assert!(rpc("SESSION_PASSWORD_NEEDED", 401).is("SESSION_PASSWORD_NEEDED"));
    assert!(rpc("PHONE_CODE_INVALID", 400).is("PHONE_CODE_INVALID"));
    assert!(rpc("PHONE_CODE_EXPIRED", 400).is("PHONE_CODE_EXPIRED"));
    assert!(rpc("PASSWORD_HASH_INVALID", 400).is("PASSWORD_HASH_INVALID"));
    let wait = rpc("FLOOD_WAIT_31", 420);
    assert!(wait.is("FLOOD_WAIT") && wait.value == Some(31));
    let info = exchange(
        &tl::functions::account::GetPassword {},
        password_info()?.into(),
    )?;
    let check = password_proof(info.into())?;
    assert!(
        matches!(&check.password, tl::enums::InputCheckPasswordSrp::Srp(p)
        if p.srp_id == 19 && p.a.len() == 256 && p.m1.len() == 32)
    );
    assert!(matches!(
        on_auth(exchange(&check, auth_reply())?, attempt, active),
        Step::VerifyIdentity
    ));
    let mut unsupported = password_info()?;
    unsupported.current_algo = Some(tl::enums::PasswordKdfAlgo::Unknown);
    assert!(password_proof(unsupported).is_err());

    let cancel = request::CancelCode {
        phone_number: send.phone_number,
        phone_code_hash: last.phone_code_hash,
    };
    for result in [true, false] {
        assert_eq!(exchange(&cancel, result)?, result);
    }
    let replaced = Some(Attempt {
        generation: 4,
        ..attempt
    });
    let other_account = Some(Attempt {
        account: 3,
        ..attempt
    });
    for current in [None, replaced, other_account] {
        let already_authorized = fixture::SentCodeSuccess {
            authorization: auth_reply(),
        }
        .into();
        assert!(matches!(
            on_sent(exchange(&resend, already_authorized)?, attempt, current),
            Some(Step::QuarantineAndRevoke)
        ));
        assert!(matches!(
            on_auth(exchange(&check, auth_reply())?, attempt, current),
            Step::QuarantineAndRevoke
        ));
    }
    println!(
        "auth: App -> SMS metadata and replacement hash; retries/2FA, local SRP proof, unsupported challenges, cancel replies and late-success quarantine passed"
    );
    Ok(())
}
