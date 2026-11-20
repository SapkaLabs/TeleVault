use std::{
    ffi::{OsStr, OsString, c_void},
    fs::{self, OpenOptions},
    io,
    mem::{size_of, size_of_val},
    os::windows::{
        ffi::{OsStrExt, OsStringExt},
        fs::{MetadataExt, OpenOptionsExt},
        io::{AsRawHandle, FromRawHandle, OwnedHandle},
    },
    path::{Path, PathBuf},
    ptr::null_mut,
};

use windows_sys::Win32::{
    Foundation::{HANDLE, LocalFree},
    Security::{
        ACCESS_ALLOWED_ACE, ACL,
        Authorization::{
            ConvertSidToStringSidW, ConvertStringSecurityDescriptorToSecurityDescriptorW,
            GetSecurityInfo, SDDL_REVISION_1, SE_FILE_OBJECT,
        },
        CONTAINER_INHERIT_ACE, DACL_SECURITY_INFORMATION, GetAce, GetSecurityDescriptorControl,
        GetTokenInformation, OBJECT_INHERIT_ACE, OWNER_SECURITY_INFORMATION, RevertToSelf,
        SE_DACL_PROTECTED, SECURITY_ATTRIBUTES, TOKEN_QUERY, TOKEN_USER, TokenElevationType,
        TokenSessionId, TokenUser,
    },
    Storage::FileSystem::{
        CreateDirectoryW, FILE_ALL_ACCESS, FILE_ATTRIBUTE_REPARSE_POINT,
        FILE_FLAG_BACKUP_SEMANTICS, FILE_FLAG_OPEN_REPARSE_POINT, READ_CONTROL,
    },
    System::{
        Com::CoTaskMemFree,
        Pipes::{GetNamedPipeServerProcessId, ImpersonateNamedPipeClient},
        Threading::{
            GetCurrentProcess, GetCurrentThread, OpenProcess, OpenProcessToken, OpenThreadToken,
            PROCESS_QUERY_LIMITED_INFORMATION,
        },
    },
    UI::Shell::{FOLDERID_LocalAppData, SHGetKnownFolderPath},
};

#[derive(Clone, Debug, Eq, PartialEq)]
pub struct WindowsOwner {
    sid: String,
    elevation: u32,
    session: u32,
}

impl WindowsOwner {
    pub fn pipe_name(&self) -> String {
        format!(r"\\.\pipe\TeleVault.{}.v1", self.sid)
    }

    pub fn current() -> io::Result<Self> {
        let token = open_process_token(unsafe { GetCurrentProcess() })?;
        identity(token.as_raw_handle())
    }

    pub fn verify_pipe_server(&self, pipe: HANDLE) -> io::Result<u32> {
        let mut server_id = 0;
        checked(unsafe { GetNamedPipeServerProcessId(pipe, &mut server_id) })?;
        let process =
            owned(unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, server_id) })?;
        let token = open_process_token(process.as_raw_handle())?;
        self.matches(identity(token.as_raw_handle())?)?;
        Ok(server_id)
    }

    pub fn verify_pipe_client(&self, pipe: HANDLE) -> io::Result<()> {
        checked(unsafe { ImpersonateNamedPipeClient(pipe) })?;
        // Resume the server identity on this OS thread before returning or awaiting I/O.
        let mut token = null_mut();
        let opened = unsafe { OpenThreadToken(GetCurrentThread(), TOKEN_QUERY, 1, &mut token) };
        let token = checked(opened).and_then(|()| owned(token));
        if unsafe { RevertToSelf() } == 0 {
            std::process::abort();
        }
        self.matches(identity(token?.as_raw_handle())?)
    }

    fn matches(&self, actual: Self) -> io::Result<()> {
        if *self == actual {
            Ok(())
        } else {
            Err(access_denied())
        }
    }

    pub fn security(&self, inheritance: &str, rights: &str) -> io::Result<SecurityDescriptor> {
        let sddl = wide(format!(
            "O:{}D:P(A;{inheritance};{rights};;;{})",
            self.sid, self.sid
        ));
        let mut descriptor = null_mut();
        checked(unsafe {
            ConvertStringSecurityDescriptorToSecurityDescriptorW(
                sddl.as_ptr(),
                SDDL_REVISION_1,
                &mut descriptor,
                null_mut(),
            )
        })?;
        Ok(SecurityDescriptor(LocalAllocation(descriptor)))
    }

    pub fn private_directory(&self, path: &Path, create: bool) -> io::Result<()> {
        if create {
            let descriptor = self.security("OICI", "FA")?;
            let path = wide(path);
            let created = unsafe { CreateDirectoryW(path.as_ptr(), &descriptor.attributes()) };
            if created == 0 {
                let error = io::Error::last_os_error();
                if error.kind() != io::ErrorKind::AlreadyExists {
                    return Err(error);
                }
            }
        }

        let directory = OpenOptions::new()
            .access_mode(READ_CONTROL)
            .custom_flags(FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT)
            .open(path)?;
        let metadata = directory.metadata()?;
        if !metadata.is_dir() || metadata.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT != 0 {
            return Err(access_denied());
        }
        let (mut owner, mut acl, mut descriptor) = (null_mut(), null_mut::<ACL>(), null_mut());
        let error = unsafe {
            GetSecurityInfo(
                directory.as_raw_handle(),
                SE_FILE_OBJECT,
                OWNER_SECURITY_INFORMATION | DACL_SECURITY_INFORMATION,
                &mut owner,
                null_mut(),
                &mut acl,
                null_mut(),
                &mut descriptor,
            )
        };
        if error != 0 {
            return Err(io::Error::from_raw_os_error(error as i32));
        }
        let _descriptor = LocalAllocation(descriptor);
        let mut control = 0;
        let mut revision = 0;
        checked(unsafe { GetSecurityDescriptorControl(descriptor, &mut control, &mut revision) })?;
        if control & SE_DACL_PROTECTED == 0
            || owner.is_null()
            || sid_text(owner)? != self.sid
            || acl.is_null()
            || unsafe { (*acl).AceCount } != 1
        {
            return Err(access_denied());
        }
        let mut ace = null_mut();
        checked(unsafe { GetAce(acl, 0, &mut ace) })?;
        let header = unsafe { &*ace.cast::<windows_sys::Win32::Security::ACE_HEADER>() };
        if header.AceType != 0
            || header.AceFlags as u32 != OBJECT_INHERIT_ACE | CONTAINER_INHERIT_ACE
        {
            return Err(access_denied());
        }
        let allow = unsafe { &*ace.cast::<ACCESS_ALLOWED_ACE>() };
        if allow.Mask != FILE_ALL_ACCESS
            || sid_text((&raw const allow.SidStart).cast_mut().cast())? != self.sid
        {
            return Err(access_denied());
        }
        Ok(())
    }
}

pub fn local_app_data() -> io::Result<PathBuf> {
    let mut location = null_mut();
    let result =
        unsafe { SHGetKnownFolderPath(&FOLDERID_LocalAppData, 0, null_mut(), &mut location) };
    if result < 0 || location.is_null() {
        return Err(io::Error::other(
            "Windows user data location is unavailable",
        ));
    }
    let path = PathBuf::from(unsafe { wide_owned(location) });
    unsafe { CoTaskMemFree(location.cast()) };
    Ok(path)
}

pub fn regular_file(path: &Path) -> io::Result<bool> {
    match fs::symlink_metadata(path) {
        Ok(metadata)
            if metadata.is_file()
                && metadata.file_attributes() & FILE_ATTRIBUTE_REPARSE_POINT == 0 =>
        {
            Ok(true)
        }
        Ok(_) => Err(access_denied()),
        Err(error) if error.kind() == io::ErrorKind::NotFound => Ok(false),
        Err(error) => Err(error),
    }
}

pub fn wide(value: impl AsRef<OsStr>) -> Vec<u16> {
    value.as_ref().encode_wide().chain([0]).collect()
}

unsafe fn wide_owned(pointer: *const u16) -> OsString {
    let mut length = 0;
    while unsafe { *pointer.add(length) } != 0 {
        length += 1;
    }
    OsString::from_wide(unsafe { std::slice::from_raw_parts(pointer, length) })
}

pub struct SecurityDescriptor(LocalAllocation);

impl SecurityDescriptor {
    pub fn attributes(&self) -> SECURITY_ATTRIBUTES {
        SECURITY_ATTRIBUTES {
            nLength: size_of::<SECURITY_ATTRIBUTES>() as u32,
            lpSecurityDescriptor: self.0.0,
            bInheritHandle: 0,
        }
    }
}

struct LocalAllocation(*mut c_void);

impl Drop for LocalAllocation {
    fn drop(&mut self) {
        unsafe { LocalFree(self.0) };
    }
}

fn open_process_token(process: HANDLE) -> io::Result<OwnedHandle> {
    let mut token = null_mut();
    checked(unsafe { OpenProcessToken(process, TOKEN_QUERY, &mut token) })?;
    owned(token)
}

fn identity(token: HANDLE) -> io::Result<WindowsOwner> {
    let mut required = 0;
    unsafe { GetTokenInformation(token, TokenUser, null_mut(), 0, &mut required) };
    if required < size_of::<TOKEN_USER>() as u32 {
        return Err(io::Error::last_os_error());
    }
    let mut storage = vec![0_usize; (required as usize).div_ceil(size_of::<usize>())];
    checked(unsafe {
        GetTokenInformation(
            token,
            TokenUser,
            storage.as_mut_ptr().cast(),
            size_of_val(storage.as_slice()) as u32,
            &mut required,
        )
    })?;
    let user = unsafe { &*storage.as_ptr().cast::<TOKEN_USER>() };
    let sid = sid_text(user.User.Sid)?;
    let mut elevation = 0_u32;
    let mut session = 0_u32;
    checked(unsafe {
        GetTokenInformation(
            token,
            TokenElevationType,
            (&raw mut elevation).cast(),
            4,
            &mut required,
        )
    })?;
    checked(unsafe {
        GetTokenInformation(
            token,
            TokenSessionId,
            (&raw mut session).cast(),
            4,
            &mut required,
        )
    })?;
    Ok(WindowsOwner {
        sid,
        elevation,
        session,
    })
}

fn sid_text(sid: *mut c_void) -> io::Result<String> {
    let mut text = null_mut();
    checked(unsafe { ConvertSidToStringSidW(sid, &mut text) })?;
    let _allocation = LocalAllocation(text.cast());
    unsafe { wide_owned(text) }
        .into_string()
        .map_err(|_| access_denied())
}

fn owned(handle: HANDLE) -> io::Result<OwnedHandle> {
    if handle.is_null() {
        Err(io::Error::last_os_error())
    } else {
        Ok(unsafe { OwnedHandle::from_raw_handle(handle) })
    }
}

fn checked(result: i32) -> io::Result<()> {
    if result == 0 {
        Err(io::Error::last_os_error())
    } else {
        Ok(())
    }
}

fn access_denied() -> io::Error {
    io::ErrorKind::PermissionDenied.into()
}
