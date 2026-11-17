// Throwaway orchestration. Stdio bridge is private; never expose these controls over HTTP.
import {spawn} from 'node:child_process';
import {createInterface} from 'node:readline';
import {randomBytes} from 'node:crypto';
import {fileURLToPath} from 'node:url';
import path from 'node:path';
const root=path.dirname(fileURLToPath(import.meta.url));
export async function start(){
  const backend=spawn('python',['-u',path.join(root,'probe.py')],{windowsHide:true});
  const queue=[],waiting=[],diagnostics=[];
  createInterface({input:backend.stdout}).on('line',l=>{const item=JSON.parse(l);waiting.length?waiting.shift()(item):queue.push(item);});
  backend.stderr.on('data',d=>diagnostics.push(d.toString()));
  const next=()=>queue.length?Promise.resolve(queue.shift()):new Promise(r=>waiting.push(r));
  const ready=await next();
  const control=async command=>{backend.stdin.write(JSON.stringify(command)+'\n');return await next();};
  const exe=path.join(root,'ipc/bin/Debug/net10.0-windows/PipeProbe.exe');
  const pipeName='TeleVault-prototype-'+randomBytes(12).toString('hex');
  const pipe=spawn(exe,['server',pipeName],{windowsHide:true});
  pipe.stderr.on('data',d=>diagnostics.push(d.toString()));
  await new Promise(resolve=>createInterface({input:pipe.stdout}).on('line',async line=>{
    if(line==='READY')resolve();
    if(line==='LAUNCH'){const response=await control({action:'issue'});pipe.stdin.write(response.url+'\n');}
  }));
  const launch=()=>new Promise((resolve,reject)=>{
    const client=spawn(exe,['client',pipeName],{windowsHide:true});let value='';
    client.stdout.on('data',d=>value+=d);client.on('exit',code=>code?reject(Error('IPC client failed')):resolve(value.trim()));
  });
  const close=async()=>{await control({action:'exit'});pipe.kill();};
  return {...ready,control,launch,close,diagnostics,pids:[backend.pid,pipe.pid]};
}
if(typeof process!=='undefined' && process.argv[1]===fileURLToPath(import.meta.url)){
  const probe=await start();
  // Synthetic bootstrap only. Production launcher opens it without logging it.
  console.log('THROWAWAY. Open the synthetic URL within 60 seconds:');
  console.log(await probe.launch());
  console.log('Press Enter to stop.');
  for await(const line of createInterface({input:process.stdin})){break;}
  await probe.close();
}
