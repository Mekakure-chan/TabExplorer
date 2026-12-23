// From the source tree: node --experimental-default-type=module qa/SumiCpu.js
import {makeConvolution} from '../engine/lib/cpu.js';

function reference(x,weights,bias,width,height,ic,oc,k){
  const out=new Float32Array(width*height*oc), r=k>>1;
  for(let y=0;y<height;y++) for(let col=0;col<width;col++){
    const base=(y*width+col)*oc;
    for(let j=0;j<k;j++) for(let i=0;i<k;i++){
      const row=y+j-r, px=col+i-r;
      if(row<0 || row>=height || px<0 || px>=width) continue;
      for(let q=0;q<ic;q++) for(let c=0;c<oc;c++){
        out[base+c]+=x[(row*width+px)*ic+q]*weights[((j*k+i)*ic+q)*oc+c];
      }
    }
    if(bias) for(let c=0;c<oc;c++) out[base+c]+=bias[c];
  }
  return out;
}
export async function verify(){
  let seed=801;
  const data=n=>Float32Array.from({length:n},()=>{
    seed=(Math.imul(seed,1664525)+1013904223)>>>0;
    return (seed/2147483648-1)*3;
  });
  const conv=await makeConvolution();
  let count=0;
  for(const k of [1,3,5]) for(const w of [1,3,4,7,8,11,16,19]){
    const h=w===1?1:5, ic=(w%2)?3:64, oc=(w%2)?12:32;
    const args=[data(w*h*ic),data(k*k*ic*oc),w%3?data(oc):null,w,h,ic,oc,k];
    const result=conv(...args), expected=reference(...args);
    if(result.length!==expected.length || !result.every((v,i)=>Object.is(v,expected[i]))) throw Error('mismatch '+k+'/'+w);
    count++;
  }
  return count;
}

verify().then(count=>console.log('CPU equivalence passed:',count));
