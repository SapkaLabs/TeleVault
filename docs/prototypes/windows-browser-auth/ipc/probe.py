"""Finite synthetic IPC observations; starts no browser and always stops its helper."""
import pathlib
import queue
import subprocess
import threading
import uuid

ROOT = pathlib.Path(__file__).resolve().parent
EXE = ROOT / "bin/Debug/net10.0-windows/PipeProbe.exe"
NAME = "televault-synthetic-" + uuid.uuid4().hex


def run(mode):
    return subprocess.run([str(EXE), mode, NAME], text=True, capture_output=True, timeout=15)


server = subprocess.Popen([str(EXE), "server", NAME], stdin=subprocess.PIPE,
                          stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True)
lines = queue.Queue()
threading.Thread(target=lambda: [lines.put(line.rstrip()) for line in server.stdout], daemon=True).start()
client = None
try:
    assert lines.get(timeout=10) == "READY"
    print("SERVER_READY")
    for mode in ["server", "second-instance"]:
        result = run(mode)
        assert result.returncode != 0 and any(code in result.stderr for code in
                                             ("win32=5", "win32=231")), (mode, result.stderr)
        print(mode.upper(), result.stderr.strip())
    result = run("restricted")
    assert result.returncode == 0, result.stderr
    print(result.stdout.strip())
    for index in range(3):
        client = subprocess.Popen([str(EXE), "client", NAME], text=True,
                                  stdout=subprocess.PIPE, stderr=subprocess.PIPE)
        assert lines.get(timeout=12) == "LAUNCH"
        # Demonstration URL only. The parent browser experiment supplies a real ephemeral listener.
        url = "http://127.0.0.1:49152/#synthetic-" + uuid.uuid4().hex
        server.stdin.write(url + "\n")
        server.stdin.flush()
        stdout, stderr = client.communicate(timeout=12)
        assert client.returncode == 0 and stdout.strip() == url, stderr
        print("SAME_USER_HANDOFF", index + 1, "exact_uri")
        result = run("server")
        assert result.returncode != 0 and any(code in result.stderr for code in
                                             ("win32=5", "win32=231"))
        print("NAME_RETAINED_AFTER_HANDOFF", index + 1)
    result = run("invalid-client")
    assert result.returncode != 0 and lines.empty()
    print("INVALID_COMMAND_DENIED no_LAUNCH")
finally:
    if client is not None and client.poll() is None:
        client.kill()
        client.wait(timeout=5)
    server.kill()
    server.wait(timeout=5)
    print(server.stderr.read().strip())
    print("SERVER_STOPPED")

# Name release is expected only after process exit.
result = run("inspect")
assert result.returncode == 0, result.stderr
print("NAME_AVAILABLE_AFTER_EXIT")
