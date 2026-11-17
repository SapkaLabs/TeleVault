"""THROWAWAY synthetic loopback protocol experiment; not a production HTTP server.
Run python probe.py. Stdin accepts JSON controls; stdout contains synthetic launch
URLs and redacted observations. No Telegram connections, persistent grants or DB.
"""
import argparse, io, json, math, secrets, socket, struct, sys, threading, time, wave
from http.server import ThreadingHTTPServer, BaseHTTPRequestHandler
from pathlib import Path
from urllib.parse import urlsplit, parse_qs

ROOT = Path(__file__).parent
lock = threading.RLock()
command_gate = threading.Event(); command_gate.set()
state = dict(boots={}, grants={}, events=[], floor=0, epoch='synthetic-archive-1', seq=0,
             requests=[], streams=0, command_waiters=0, instance=secrets.token_hex(8))
def token(): return secrets.token_urlsafe(32)
def emit(value): print(json.dumps(value), flush=True)
def issue(ttl=60):
    with lock:
        key = token(); state['boots'][key] = time.monotonic() + ttl
        # A distinct nonsecret path forces document navigation even if a browser
        # reuses a tab; changing only the fragment would not rerun bootstrap JS.
        return origin + '/launch/' + secrets.token_hex(8) + '#' + key
def valid(key):
    g = state['grants'].get(key)
    return g if g and g['expires'] > time.monotonic() else None
def event():
    state['seq'] += 1
    state['events'].append(dict(seq=state['seq'], kind='archive-invalidated', workspace='demo'))

buf = io.BytesIO()
with wave.open(buf, 'wb') as w:
    w.setnchannels(1); w.setsampwidth(2); w.setframerate(8000)
    w.writeframes(b''.join(struct.pack('<h', int(1200*math.sin(i*2*math.pi*440/8000))) for i in range(240000)))
MEDIA = buf.getvalue()

class Server(ThreadingHTTPServer):
    daemon_threads = True
    allow_reuse_address = False
    def server_bind(self):
        self.socket.setsockopt(socket.SOL_SOCKET, socket.SO_EXCLUSIVEADDRUSE, 1)
        super().server_bind()

class Handler(BaseHTTPRequestHandler):
    def log_message(self, *args): pass
    def headers_for(self, status, kind='application/json', size=None, extra=None):
        self.send_response(status)
        for k,v in {'Content-Type':kind, 'Cache-Control':'no-store', 'Referrer-Policy':'no-referrer',
                    'X-Content-Type-Options':'nosniff', 'Cross-Origin-Resource-Policy':'same-origin',
                    'Content-Security-Policy':"default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; worker-src 'self'; media-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'"}.items(): self.send_header(k,v)
        if size is not None: self.send_header('Content-Length', str(size))
        for k,v in (extra or {}).items(): self.send_header(k,v)
        self.end_headers()
    def reply(self, status, obj):
        data=json.dumps(obj).encode(); self.headers_for(status,size=len(data)); self.wfile.write(data)
    def guard(self):
        p=urlsplit(self.path)
        # Keep only classifications, never URL queries, credentials, payloads or referrers.
        record=dict(method=self.command, route=p.path if p.path in ('/','/app.js','/sw.js','/bootstrap','/api/snapshot','/api/command','/events','/media/tone.wav','/other/media/tone.wav') else 'unknown',
                    authorization=bool(self.headers.get('Authorization')), cookie=bool(self.headers.get('Cookie')),
                    range=bool(self.headers.get('Range')), referrer=bool(self.headers.get('Referer')),
                    origin='same' if self.headers.get('Origin') == origin else 'missing' if not self.headers.get('Origin') else 'foreign')
        with lock:
            state['requests'].append(record); state['requests']=state['requests'][-300:]
        if self.headers.get('Host') != host:
            self.reply(421,dict(error='host')); return None
        if self.headers.get('Origin') not in (None,origin) or (self.command == 'POST' and self.headers.get('Origin') != origin):
            self.reply(403,dict(error='origin')); return None
        if self.headers.get('Sec-Fetch-Site') not in (None,'same-origin','none'):
            self.reply(403,dict(error='cross-site')); return None
        return p
    def auth(self):
        key=self.headers.get('Authorization','').removeprefix('Bearer ')
        with lock: g=valid(key)
        if not g: self.reply(401,dict(error='relaunch-executable')); return None,None
        return key,g
    def do_OPTIONS(self):
        if self.guard(): self.reply(403,dict(error='no-cors'))
    def do_POST(self):
        p=self.guard()
        if not p: return
        try:
            n=int(self.headers.get('Content-Length','0'))
            if not 0 < n <= 2048: return self.reply(413,dict(error='size'))
            data=json.loads(self.rfile.read(n))
        except (ValueError, UnicodeError): return self.reply(400,dict(error='body'))
        if p.path == '/bootstrap':
            with lock:
                deadline=state['boots'].pop(data.get('bootstrap',''),0)
                if deadline <= time.monotonic(): return self.reply(401,dict(error='bootstrap-expired-or-used'))
                key=token(); state['grants'][key]=dict(expires=time.monotonic()+43200,workspace='demo',streams=0)
            return self.reply(200,dict(grant=key,absoluteSeconds=43200))
        key,g=self.auth()
        if not g: return
        if p.path == '/api/command':
            with lock: state['command_waiters']+=1
            command_gate.wait(5) # Bounded, stdio-only scheduling barrier for the experiment.
            with lock: state['command_waiters']-=1
            # Command publication and its final authorization share one boundary.
            with lock:
                authorized=bool(valid(key))
                if authorized: event()
            if not authorized: return self.reply(401,dict(error='relaunch-executable'))
            return self.reply(200,dict(accepted=True))
        self.reply(404,dict(error='route'))
    def do_GET(self):
        p=self.guard()
        if not p: return
        if p.path in ('/','/app.js','/sw.js') or p.path.startswith('/launch/'):
            file={'/':'browser.html','/app.js':'app.js','/sw.js':'sw.js'}.get(p.path,'browser.html')
            data=(ROOT/file).read_bytes()
            self.headers_for(200,'text/html; charset=utf-8' if file=='browser.html' else 'text/javascript; charset=utf-8',len(data))
            self.wfile.write(data); return
        key,g=self.auth()
        if not g: return
        if p.path.startswith('/other/'):
            return self.reply(403,dict(error='workspace'))
        if p.path == '/api/snapshot':
            with lock: result=dict(workspace='demo',text='Synthetic captured text',cursor=f"demo:{state['epoch']}:{state['seq']}")
            return self.reply(200,result)
        if p.path == '/media/tone.wav':
            start,end=0,len(MEDIA)-1; status=200
            r=self.headers.get('Range')
            if r:
                try:
                    unit,span=r.split('='); a,b=span.split('-')
                    if unit!='bytes' or not a: raise ValueError()
                    start=int(a); end=min(int(b) if b else end,end)
                    if not 0<=start<=end<len(MEDIA): raise ValueError()
                    status=206
                except ValueError: return self.reply(416,dict(error='range'))
            extra={'Accept-Ranges':'bytes'}
            if status==206: extra['Content-Range']=f'bytes {start}-{end}/{len(MEDIA)}'
            self.headers_for(status,'audio/wav',end-start+1,extra); self.wfile.write(MEDIA[start:end+1]); return
        if p.path == '/events':
            return self.events(key,g,parse_qs(p.query).get('cursor',[''])[0])
        self.reply(404,dict(error='route'))
    def events(self,key,g,cursor):
        with lock:
            try:
                workspace,epoch,number=cursor.split(':'); last=int(number)
                if workspace!='demo': return self.reply(403,dict(error='workspace'))
                floor=state['floor']
                if epoch!=state['epoch'] or last<floor or last>state['seq']: return self.reply(409,dict(error='resync'))
            except ValueError: return self.reply(400,dict(error='cursor'))
            if state['streams']>=8 or g['streams']>=4: return self.reply(429,dict(error='stream-limit'))
            state['streams']+=1; g['streams']+=1
        def send(kind,data):
            self.wfile.write(f'event: {kind}\ndata: {json.dumps(data)}\n\n'.encode()); self.wfile.flush()
        try:
            self.connection.settimeout(15)
            self.headers_for(200,'text/event-stream')
            send('ready',dict(cursor=cursor))
            while True:
                with lock:
                    pending=[e for e in state['events'] if e['seq']>last]
                    end='authorization-lost' if not valid(key) else 'resync' if last<state['floor'] or len(pending)>256 or sum(len(json.dumps(e)) for e in pending)>1048576 else None
                if end: send(end,{}); break
                for e in pending:
                    # Admission cutoff: no later frame after revocation/pruning.
                    # A frame admitted before cutoff may already be in flight.
                    with lock:
                        end='authorization-lost' if not valid(key) else 'resync' if last<state['floor'] else None
                    if end: send(end,{}); return
                    send('invalidate',dict(cursor=f"demo:{state['epoch']}:{e['seq']}",**e)); last=e['seq']
                time.sleep(.05)
        except (OSError,ConnectionError): pass
        finally:
            with lock: state['streams']-=1; g['streams']-=1

class Server6(Server):
    address_family = socket.AF_INET6
    def server_bind(self):
        self.socket.setsockopt(socket.IPPROTO_IPV6, socket.IPV6_V6ONLY, 1)
        super().server_bind()

parser=argparse.ArgumentParser(); parser.add_argument('--port',type=int,default=0)
server=Server(('127.0.0.1',parser.parse_args().port),Handler)
# A localhost name can reach either address family. Own both before issuing any
# grant. A collision or unavailable IPv6 fails closed in this experiment.
try: server6=Server6(('::1',server.server_port),Handler)
except Exception:
    server.server_close()
    raise
host=f'tv-{secrets.token_hex(16)}.localhost:{server.server_port}'; origin='http://'+host
threading.Thread(target=server.serve_forever,daemon=True).start()
threading.Thread(target=server6.serve_forever,daemon=True).start()
emit(dict(ready=True,origin=origin))
for line in sys.stdin:
    try:
        command=json.loads(line); action=command['action']
        with lock:
            if action=='issue': emit(dict(url=issue(command.get('ttl',60))))
            elif action=='revoke': state['grants'].clear(); emit(dict(revoked=True))
            elif action=='restart':
                state['boots'].clear(); state['grants'].clear(); state['instance']=secrets.token_hex(8)
                emit(dict(rotated=True,archiveEpoch=state['epoch'],note='auth-instance rotation, not OS process restart'))
            elif action=='events':
                for _ in range(command.get('count',1)): event()
                emit(dict(sequence=state['seq']))
            elif action=='append-and-prune':
                event(); state['events'].clear(); state['floor']=state['seq']
                emit(dict(floor=state['floor']))
            elif action=='prune': state['events'].clear(); state['floor']=state['seq']; emit(dict(pruned=True))
            elif action=='metrics': emit(dict(requests=state['requests'],streams=state['streams'],sequence=state['seq'],command_waiters=state['command_waiters']))
            elif action=='hold-command': command_gate.clear(); emit(dict(commandHeld=True))
            elif action=='release-command': command_gate.set(); emit(dict(commandReleased=True))
            elif action=='expire':
                for g in state['grants'].values(): g['expires']=0
                emit(dict(expired=True))
            elif action=='exit': emit(dict(stopped=True)); break
            else: emit(dict(error='unknown-control'))
    except Exception as e: emit(dict(error=type(e).__name__))
server.shutdown(); server.server_close(); server6.shutdown(); server6.server_close()
