// No caches, durable storage, global session or cross-client grant map.
self.addEventListener('install',e=>e.waitUntil(self.skipWaiting()));
self.addEventListener('activate',e=>e.waitUntil(self.clients.claim()));
self.addEventListener('fetch',e=>{
  const u=new URL(e.request.url);
  if(u.origin!==self.location.origin || u.pathname!='/media/tone.wav')return;
  e.respondWith((async()=>{
    if(e.request.method!=='GET' || !e.clientId)return new Response('',{status:401});
    const client=await self.clients.get(e.clientId);
    if(!client)return new Response('',{status:401});
    const clientUrl=new URL(client.url);
    if(clientUrl.origin!==self.location.origin || !(clientUrl.pathname==='/' || /^\/launch\/[a-f0-9]{16}$/.test(clientUrl.pathname)))return new Response('',{status:401});
    const grant=await new Promise(resolve=>{
      const channel=new MessageChannel();
      const timeout=setTimeout(()=>{channel.port1.close();resolve('');},1500);
      channel.port1.onmessage=m=>{clearTimeout(timeout);channel.port1.close();resolve(typeof m.data?.grant==='string'?m.data.grant:'');};
      client.postMessage({kind:'media-grant'},[channel.port2]);
    });
    if(!grant)return new Response('',{status:401});
    const headers=new Headers(); headers.set('Authorization','Bearer '+grant);
    const range=e.request.headers.get('Range'); if(range)headers.set('Range',range);
    // Build fresh same-origin request, preserving Range without redirects/cookies.
    return fetch(u.href,{method:'GET',headers,credentials:'omit',cache:'no-store',redirect:'error'});
  })());
});
