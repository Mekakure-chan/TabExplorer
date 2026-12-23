import {enableCpu} from './cpu.js';
import {blendPatch} from './quality.js';
import Upscaler from 'upscaler';
import * as tf from '@tensorflow/tfjs';
import x2 from '@upscalerjs/esrgan-thick/2x';
import x3 from '@upscalerjs/esrgan-thick/3x';
import x4 from '@upscalerjs/esrgan-thick/4x';
import fast2 from '@upscalerjs/esrgan-medium/2x';
import fast3 from '@upscalerjs/esrgan-medium/3x';
import fast4 from '@upscalerjs/esrgan-medium/4x';
import {modelPath,getMode} from './modes.js';

export async function upscale(source: HTMLCanvasElement, pixels: Uint8ClampedArray, base: Uint8ClampedArray, scale: number, signal: AbortSignal, progress: (p:number)=>void, mode:'fast'|'quality'='quality') {
  const path=modelPath(mode,scale);
  let gpu=false;
  try { gpu=await tf.setBackend('webgl'); } catch {}
  if(!gpu && !(await tf.setBackend('cpu'))) throw new Error('AIを初期化できません。「輪郭保持」をお試しください。');
  window.chrome.webview.postMessage("BACKEND "+tf.getBackend());
  await tf.ready();
  signal.throwIfAborted();
  const definitions=mode==='fast'?{2:fast2,3:fast3,4:fast4}:{2:x2,3:x3,4:x4};
  const definition = (definitions as Record<number,typeof x2>)[scale];
  if (!definition) throw new Error('対応していない倍率です。');
  const engine = new Upscaler({model:{...definition,path}});
  const restore=gpu?null:await enableCpu(tf,()=>window.chrome.webview.postMessage("BACKEND cpu-simd"));
  try {
    await engine.getModel();
    // Fixed tensor shapes let WebGL reuse the same textures at image edges.
    // Only the inner rectangle of each overlapping patch goes to CPU memory.
    const width=source.width,height=source.height;
    // Bound the output tensor per tile as scale increases (especially on 8 GB PCs).
    const side=Math.min(getMode(mode).patchSize,scale===4?64:scale===3?80:112);
    const border=16, stride=side-2*border;
    const tw=Math.min(side,width),th=Math.min(side,height);
    const tile=document.createElement('canvas');
    tile.width=tw;tile.height=th;
    const g=tile.getContext('2d',{willReadFrequently:true})!;
    function ranges(length:number,span:number){
      const count=Math.max(1,Math.ceil((length-2*border)/stride));
      return Array.from({length:count},(_,i)=>{
        const from=i===0?0:border+i*stride;
        const to=i===count-1?length:border+(i+1)*stride;
        const start=Math.min(length-span,Math.max(0,from-border));
        return {from,to,start};
      });
    }
    const xs=ranges(width,tw),ys=ranges(height,th);
    let done=0;
    g.globalCompositeOperation='copy';
    for(const y of ys)for(const x of xs){
      signal.throwIfAborted();
      g.drawImage(source,x.start,y.start,tw,th,0,0,tw,th);
      const prediction=await engine.upscale(tile,{output:'tensor',awaitNextFrame:false,signal});
      try {
        const rgb=prediction.dataSync();
        if(rgb.length!==tw*th*scale*scale*3)throw new Error('AIの出力サイズが一致しません。');
        blendPatch(base,pixels,width,height,scale,rgb,tw,x,y);
      } finally {prediction.dispose();}
      progress(++done/(xs.length*ys.length));
    }
  } finally {
    if(restore)restore();
    await engine.dispose();
    // Each worker owns one image. Drop cached textures before encoding it.
    if(gpu)tf.removeBackend('webgl');
  }
}
