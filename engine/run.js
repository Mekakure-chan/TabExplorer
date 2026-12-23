import {upscale} from './lib/ai';
import {detectImageType,validateInput,outputDimensions} from './lib/core';
import {reconstruct} from './lib/quality';
const send=s=>window.chrome.webview.postMessage(s);
let last=-1, lastSent=0;
// A slow AI tile is real progress even if the whole percentage hasn't changed.
// Keep the existing update rate for quick tiles and the non-AI stages.
function progress(n, tile=false){
 const value=tile?Math.floor(n*100)/100:Math.floor(n);
 if(value<=last)return;
 const now=performance.now();
 if(Math.floor(value)===Math.floor(last) && now-lastSent<1000)return;
 send('P '+value);last=value;lastSent=now;
}
async function run(){
 const params=new URLSearchParams(location.search), mode=params.get('mode'), scale=Number(params.get('scale')), type='image/'+params.get('type');
 let input=await new Promise(resolve=>{
  const blocks=[];
  const receive=e=>{
    if(e.data==='END'){window.chrome.webview.removeEventListener('message',receive);send('P 1');resolve(new Blob(blocks));return}
    const bin=atob(e.data), block=new Uint8Array(bin.length);
    for(let i=0;i<bin.length;i++)block[i]=bin.charCodeAt(i);
    blocks.push(block);
  };
  window.chrome.webview.addEventListener('message',receive);
  send('READY');
 });
 const kind=detectImageType(new Uint8Array(await input.slice(0,12).arrayBuffer()));
 if(!kind)throw Error('PNG・JPEG・WebPのみ対応しています。');
 // Image.decode can wait indefinitely for a drawing frame in a hidden host.
 progress(2);
 const im=await createImageBitmap(input.slice(0,input.size,kind));
 progress(3);const w=im.width,h=im.height;
 validateInput(w,h,input.size);input=null;
 const size=outputDimensions(w,h,scale);
 const source=document.createElement('canvas'); source.width=w;source.height=h;
 const sc=source.getContext('2d',{willReadFrequently:true});sc.drawImage(im,0,0);im.close();
 const pixels=sc.getImageData(0,0,w,h).data;
 const signal=new AbortController().signal;
 const ai=mode!=='resize';
 const base=await reconstruct(pixels,w,h,scale,signal,n=>progress(n*(ai?12:90)));
 if(ai)await upscale(source,pixels,base,scale,signal,n=>progress(12+76*n,true),mode);
 source.width=source.height=0;
 const output=document.createElement('canvas');
 output.width=size.width;output.height=size.height;
 const ctx=output.getContext('2d',{willReadFrequently:true});
 ctx.putImageData(new ImageData(base,size.width,size.height),0,0);
 if(type==='image/jpeg'){ctx.globalCompositeOperation='destination-over';ctx.fillStyle='#fff';ctx.fillRect(0,0,size.width,size.height);}
 progress(95);
 const blob=await new Promise(resolve=>output.toBlob(resolve,type,.95));
 output.width=output.height=0;
 if(!blob || blob.type!==type)throw Error('指定形式で保存できません。');
 // Bound interop messages and never pass a path or a filename to the web content.
 for(let start=0;start<blob.size;start+=196608){
  const block=blob.slice(start,start+196608);
  const payload=await new Promise((resolve,reject)=>{const reader=new FileReader();reader.onload=()=>resolve(reader.result.split(',')[1]);reader.onerror=reject;reader.readAsDataURL(block)});
  send('DATA '+payload);
 }
 send('DONE '+size.width+'x'+size.height);
}
window.addEventListener('load',()=>run().catch(e=>send('ERROR '+String(e.message||e).slice(0,240))));
