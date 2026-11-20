use std::{
    future::Future,
    io,
    pin::Pin,
    sync::Arc,
    task::{Context, Poll},
    time::Duration,
};

use axum::{Router, serve::Listener};
use hyper::server::conn::http1;
use hyper_util::{
    rt::{TokioIo, TokioTimer},
    service::TowerToHyperService,
};
use tokio::{
    io::{AsyncRead, AsyncWrite, ReadBuf},
    net::TcpListener,
    sync::Semaphore,
    task::JoinSet,
    time::Sleep,
};

const WRITE_TIMEOUT: Duration = Duration::from_secs(15);

const HEADER_DEADLINE: Duration = Duration::from_secs(5);
const MAX_HEADER_BYTES: usize = 16 * 1024;
const MAX_HEADERS: usize = 48;

pub async fn serve(mut listener: TcpListener, router: Router, connections: Arc<Semaphore>) {
    let mut server = http1::Builder::new();
    server
        .timer(TokioTimer::new())
        .header_read_timeout(HEADER_DEADLINE)
        .max_header_size(MAX_HEADER_BYTES)
        .max_buf_size(32 * 1024)
        .max_headers(MAX_HEADERS);

    let mut tasks = JoinSet::new();
    loop {
        let (socket, _) = Listener::accept(&mut listener).await;
        while tasks.try_join_next().is_some() {}
        let Ok(permit) = Arc::clone(&connections).try_acquire_owned() else {
            continue;
        };
        let _ = socket.set_nodelay(true);
        let _ = socket2::SockRef::from(&socket).set_send_buffer_size(64 * 1024);
        let connection = server.serve_connection(
            TokioIo::new(WriteDeadline::new(socket, WRITE_TIMEOUT)),
            TowerToHyperService::new(router.clone()),
        );
        tasks.spawn(async move {
            let _permit = permit;
            let _ = connection.await;
        });
    }
}
struct WriteDeadline<T> {
    inner: T,
    timeout: Duration,
    stalled: Option<Pin<Box<Sleep>>>,
}

impl<T> WriteDeadline<T> {
    fn new(inner: T, timeout: Duration) -> Self {
        Self {
            inner,
            timeout,
            stalled: None,
        }
    }

    fn track<O>(&mut self, cx: &mut Context<'_>, poll: Poll<io::Result<O>>) -> Poll<io::Result<O>> {
        if poll.is_ready() {
            self.stalled = None;
            return poll;
        }
        let deadline = self
            .stalled
            .get_or_insert_with(|| Box::pin(tokio::time::sleep(self.timeout)));
        if deadline.as_mut().poll(cx).is_ready() {
            Poll::Ready(Err(io::ErrorKind::TimedOut.into()))
        } else {
            Poll::Pending
        }
    }
}

impl<T: AsyncRead + Unpin> AsyncRead for WriteDeadline<T> {
    fn poll_read(
        mut self: Pin<&mut Self>,
        cx: &mut Context<'_>,
        data: &mut ReadBuf<'_>,
    ) -> Poll<io::Result<()>> {
        Pin::new(&mut self.inner).poll_read(cx, data)
    }
}

impl<T: AsyncWrite + Unpin> AsyncWrite for WriteDeadline<T> {
    fn poll_write(
        mut self: Pin<&mut Self>,
        cx: &mut Context<'_>,
        data: &[u8],
    ) -> Poll<io::Result<usize>> {
        let poll = Pin::new(&mut self.inner).poll_write(cx, data);
        self.track(cx, poll)
    }

    fn poll_flush(mut self: Pin<&mut Self>, cx: &mut Context<'_>) -> Poll<io::Result<()>> {
        let poll = Pin::new(&mut self.inner).poll_flush(cx);
        self.track(cx, poll)
    }

    fn poll_shutdown(mut self: Pin<&mut Self>, cx: &mut Context<'_>) -> Poll<io::Result<()>> {
        let poll = Pin::new(&mut self.inner).poll_shutdown(cx);
        self.track(cx, poll)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::{
        convert::Infallible,
        net::{Ipv4Addr, SocketAddr},
        time::Instant,
    };

    use axum::{
        body::{Body, Bytes},
        routing::get,
    };
    use tokio::{
        io::{AsyncReadExt, AsyncWriteExt},
        net::TcpStream,
        time::timeout,
    };

    async fn start(
        router: Router,
        connections: Arc<Semaphore>,
    ) -> (SocketAddr, tokio::task::JoinHandle<()>) {
        let listener = TcpListener::bind((Ipv4Addr::LOCALHOST, 0)).await.unwrap();
        let address = listener.local_addr().unwrap();
        (address, tokio::spawn(serve(listener, router, connections)))
    }

    async fn response(address: SocketAddr, request: &str) -> Vec<u8> {
        let mut socket = TcpStream::connect(address).await.unwrap();
        socket.write_all(request.as_bytes()).await.unwrap();
        let mut output = Vec::new();
        timeout(Duration::from_secs(8), socket.read_to_end(&mut output))
            .await
            .unwrap()
            .unwrap();
        output
    }

    #[tokio::test]
    async fn parser_rejects_large_headers_and_closes_incomplete_headers() {
        let (address, server) = start(
            Router::new().route("/", get(|| async { "ready" })),
            Arc::new(Semaphore::new(3)),
        )
        .await;
        let rows: String = (0..MAX_HEADERS + 1)
            .map(|index| format!("X-Header-{index}: test\r\n"))
            .collect();
        let count = response(
            address,
            &format!("GET / HTTP/1.1\r\nHost: 127.0.0.1\r\n{rows}\r\n"),
        )
        .await;
        assert!(count.starts_with(b"HTTP/1.1 431 "));
        let value = "x".repeat(MAX_HEADER_BYTES + 1);
        let size = response(
            address,
            &format!("GET / HTTP/1.1\r\nHost: 127.0.0.1\r\nX-Header: {value}\r\n\r\n"),
        )
        .await;
        assert!(size.starts_with(b"HTTP/1.1 431 "));

        let started = Instant::now();
        let incomplete = response(address, "GET / HTTP/1.1\r\nHost: 127.0.0.1\r\n").await;
        assert!(started.elapsed() >= HEADER_DEADLINE.saturating_sub(Duration::from_millis(100)));
        assert!(incomplete.is_empty() || incomplete.starts_with(b"HTTP/1.1 408 "));
        assert!(
            response(
                address,
                "GET / HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n"
            )
            .await
            .starts_with(b"HTTP/1.1 200 ")
        );
        server.abort();
    }

    #[tokio::test]
    async fn unread_tcp_response_loses_its_slot_and_a_new_client_can_connect() {
        static CHUNK: [u8; 65_536] = [b'x'; 65_536];
        let slots = Arc::new(Semaphore::new(1));
        let router = Router::new().route("/", get(|| async { "ready" })).route(
            "/stream",
            get(|| async {
                Body::from_stream(futures_util::stream::repeat(Ok::<_, Infallible>(
                    Bytes::from_static(&CHUNK),
                )))
            }),
        );
        let (address, server) = start(router, Arc::clone(&slots)).await;
        let mut unread = TcpStream::connect(address).await.unwrap();
        socket2::SockRef::from(&unread)
            .set_recv_buffer_size(4096)
            .unwrap();
        unread
            .write_all(b"GET /stream HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n")
            .await
            .unwrap();
        timeout(Duration::from_secs(3), async {
            while slots.available_permits() != 0 {
                tokio::time::sleep(Duration::from_millis(10)).await;
            }
        })
        .await
        .expect("the first connection owns the sole slot");

        let mut rejected = TcpStream::connect(address).await.unwrap();
        let mut ignored = [0_u8; 1];
        let result = timeout(Duration::from_secs(3), rejected.read(&mut ignored))
            .await
            .expect("a full listener should close the new socket");
        assert!(matches!(result, Ok(0) | Err(_)));

        timeout(WRITE_TIMEOUT + Duration::from_secs(5), async {
            while slots.available_permits() != 1 {
                tokio::time::sleep(Duration::from_millis(20)).await;
            }
        })
        .await
        .expect("the blocked TCP write must release its slot");
        assert!(
            response(
                address,
                "GET / HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n"
            )
            .await
            .starts_with(b"HTTP/1.1 200 ")
        );
        server.abort();
    }

    #[tokio::test]
    async fn tcp_reset_before_response_releases_the_connection_slot() {
        let (entered, received) = tokio::sync::oneshot::channel();
        let (finish, released) = tokio::sync::oneshot::channel();
        let route_signals = Arc::new(tokio::sync::Mutex::new(Some((entered, released))));
        let router = Router::new().route("/", get(|| async { "ready" })).route(
            "/disconnect",
            get(move || {
                let route_signals = Arc::clone(&route_signals);
                async move {
                    let (entered, released) = route_signals.lock().await.take().unwrap();
                    entered.send(()).unwrap();
                    let _ = released.await;
                    "closed peer"
                }
            }),
        );
        let slots = Arc::new(Semaphore::new(1));
        let (address, server) = start(router, Arc::clone(&slots)).await;
        let mut client = TcpStream::connect(address).await.unwrap();
        client
            .write_all(b"GET /disconnect HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n")
            .await
            .unwrap();
        timeout(Duration::from_secs(3), received)
            .await
            .unwrap()
            .unwrap();
        socket2::SockRef::from(&client)
            .set_linger(Some(Duration::ZERO))
            .unwrap();
        drop(client);
        let _ = finish.send(());

        let before = timeout(Duration::from_secs(3), Arc::clone(&slots).acquire_owned())
            .await
            .expect("a disconnected client must release its slot")
            .unwrap();
        drop(before);
        assert!(
            response(
                address,
                "GET / HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n"
            )
            .await
            .starts_with(b"HTTP/1.1 200 ")
        );
        server.abort();
    }

    #[tokio::test]
    async fn stalled_transport_write_closes_with_a_deadline() {
        let (writer, _unread) = tokio::io::duplex(16);
        let mut bounded = WriteDeadline::new(writer, Duration::from_millis(25));
        let failure = bounded
            .write_all(&[1; 128])
            .await
            .expect_err("unread stream stalls");
        assert_eq!(failure.kind(), io::ErrorKind::TimedOut);
    }
}
