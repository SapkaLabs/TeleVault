// All credentials remain in this closure. No browser storage and no global token.
(() => {
  let bootstrap=location.hash.slice(1); history.replaceState(null,'','/');
  let grant='', cursor='', stream;
  const report={checks:[],events:[],authorized:false}; window.probe=report;
  const out=(item)=>{report.checks.push(item);document.querySelector('#output').textContent=JSON.stringify(report,null,2);};
  const api=async(path,options={})=>{
    if (!path.startsWith('/') || path.startsWith('//')) throw Error('origin');
    return fetch(path,{...options,credentials:'omit',cache:'no-store',redirect:'error',headers:{'Authorization':'Bearer '+grant,...options.headers}});
  };
  // A worker can restart freely: it asks ONLY the initiating client for its
  // in-memory grant. An unauthenticated tab never inherits another tab's grant.
  navigator.serviceWorker.addEventListener('message', e=>{
    if(e.source!==navigator.serviceWorker.controller || e.data?.kind!=='media-grant' || !e.ports[0]) return;
    e.ports[0].postMessage({grant});
  });
  async function snapshot(){const r=await api('/api/snapshot'); const x=await r.json(); if(r.ok)cursor=x.cursor; out({snapshot:r.status,...x}); return r.status;}
  async function events(){
    stream?.abort(); stream=new AbortController();
    const r=await api('/events?cursor='+encodeURIComponent(cursor),{signal:stream.signal});
    out({stream:r.status}); if(!r.ok)return;
    const reader=r.body.getReader(),decoder=new TextDecoder(); let pending='';
    try {while(true){const {value,done}=await reader.read();if(done)break;pending+=decoder.decode(value,{stream:true});let cut;
      while((cut=pending.indexOf('\n\n'))>=0){const block=pending.slice(0,cut);pending=pending.slice(cut+2);report.events.push(block);out({event:block});}
    }} catch(e){out({streamEnd:e.name});}
  }
  report.read=snapshot;
  report.checkPath=async path=>{const r=await api(path);return {status:r.status,body:await r.text()};};
  report.cursor=()=>cursor;
  report.startEvents=()=>{events();return true;};
  report.stopEvents=()=>stream?.abort();
  report.change=async()=>{const r=await api('/api/command',{method:'POST',headers:{'Content-Type':'application/json'},body:'{}'});return r.status;};
  document.querySelector('#snapshot').onclick=snapshot;
  document.querySelector('#events').onclick=()=>events();
  document.querySelector('#stop').onclick=()=>stream?.abort();
  document.querySelector('#change').onclick=async()=>out({change:await report.change()});
  (async()=>{
    try {
      await navigator.serviceWorker.register('/sw.js',{scope:'/'}); await navigator.serviceWorker.ready;
      if(!navigator.serviceWorker.controller)await new Promise(resolve=>navigator.serviceWorker.addEventListener('controllerchange',resolve,{once:true}));
      if(bootstrap){const r=await fetch('/bootstrap',{method:'POST',credentials:'omit',cache:'no-store',redirect:'error',headers:{'Content-Type':'application/json'},body:JSON.stringify({bootstrap})});
        bootstrap=''; const data=await r.json(); if(r.ok)grant=data.grant; out({bootstrap:r.status});}
      report.authorized=!!grant;
      document.querySelector('#status').textContent=grant?'Authorized for this tab; 12-hour absolute limit.':'Access required. Reopen through the executable.';
      await snapshot();
      const media=document.querySelector('#media');
      media.addEventListener('loadedmetadata',()=>out({nativeMedia:'loaded',duration:media.duration}));
      media.addEventListener('error',()=>out({nativeMedia:'denied-or-unavailable',code:media.error?.code}));
      media.src='/media/tone.wav';
      report.ready=true;
    }catch(e){out({failed:e.name});report.ready=true;}
  })();
})();
