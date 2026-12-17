// Catmull-Rom reconstruction in premultiplied alpha. A local range limit
// prevents the negative lobes from creating bright/dark rings beside edges.
const clamp=(v,lo,hi)=>Math.max(lo,Math.min(hi,v));
const kernel=x=>{x=Math.abs(x);return x<1?1.5*x*x*x-2.5*x*x+1:x<2?-.5*x*x*x+2.5*x*x-4*x+2:0;};
function validate(source,w,h,scale){
 if(!Number.isInteger(w)||!Number.isInteger(h)||w<1||h<1||![2,3,4].includes(scale)||source.length!==w*h*4||w*h*scale*scale>16_000_000)throw new Error('画像サイズまたは倍率を確認してください。');
}
function axis(length,scale){
 const indices=new Int32Array(length*scale*4),weights=new Float32Array(indices.length);
 for(let x=0;x<length*scale;x++){const s=(x+.5)/scale-.5,base=Math.floor(s);for(let k=0;k<4;k++){indices[x*4+k]=clamp(base+k-1,0,length-1);weights[x*4+k]=kernel(s-base-k+1);}}
 return {indices,weights};
}
// Hidden WebView timers can be throttled. Yield without relying on a repaint.
const channel=new MessageChannel();
async function yieldRows(signal){await new Promise(resolve=>{channel.port1.onmessage=()=>resolve();channel.port2.postMessage(0)});signal?.throwIfAborted();}
export async function reconstruct(source,width,height,scale,signal,progress=(_value)=>{}){
 validate(source,width,height,scale);signal?.throwIfAborted();
 const ow=width*scale,oh=height*scale,out=new Uint8ClampedArray(ow*oh*4),ax=axis(width,scale),ay=axis(height,scale);
 for(let y=0;y<oh;y++){
  for(let x=0;x<ow;x++){
   const p=(y*ow+x)*4;let r=0,g=0,b=0,a=0,loR=255,loG=255,loB=255,hiR=0,hiG=0,hiB=0,loA=255,hiA=0;
   for(let j=0;j<4;j++)for(let i=0;i<4;i++){
    const q=(ay.indices[y*4+j]*width+ax.indices[x*4+i])*4,alpha=source[q+3],weight=ax.weights[x*4+i]*ay.weights[y*4+j];
    r+=source[q]*alpha*weight;g+=source[q+1]*alpha*weight;b+=source[q+2]*alpha*weight;a+=alpha*weight;
    if((i===1||i===2)&&(j===1||j===2)){
     loA=Math.min(loA,alpha);hiA=Math.max(hiA,alpha);
     if(alpha){loR=Math.min(loR,source[q]);hiR=Math.max(hiR,source[q]);loG=Math.min(loG,source[q+1]);hiG=Math.max(hiG,source[q+1]);loB=Math.min(loB,source[q+2]);hiB=Math.max(hiB,source[q+2]);}
    }
   }
   out[p+3]=clamp(a,loA,hiA);
   if(out[p+3]&&a>1e-6){out[p]=clamp(r/a,loR,hiR);out[p+1]=clamp(g/a,loG,hiG);out[p+2]=clamp(b/a,loB,hiB);}
  }
  if(y%16===15){progress((y+1)/oh);await yieldRows(signal);}
 }
 signal?.throwIfAborted();progress(1);return out;
}
// Keep neural detail inside the original local color range. Transparent
// boundaries use the premultiplied reconstruction, not black-backed AI RGB.
// The reconstruction buffer already holds the alpha and fallback RGB.
// Disjoint inner rectangles cover the output once, leaving transparent edges
// untouched. Round each prediction to a byte before the original blend.
export function blendPatch(base,source,width,height,scale,rgb,tileWidth,xRange,yRange){
 const ow=width*scale;
 for(let y=yRange.from*scale;y<yRange.to*scale;y++){
  let at=((y-yRange.start*scale)*tileWidth+xRange.from-xRange.start)*scale*3;
  const iy=Math.floor((y+.5)/scale-.5);
  const top=clamp(iy,0,height-1)*width,bottom=clamp(iy+1,0,height-1)*width;
  for(let x=xRange.from*scale;x<xRange.to*scale;x++,at+=3){
   const ix=Math.floor((x+.5)/scale-.5),p=(y*ow+x)*4;
   const left=clamp(ix,0,width-1),right=clamp(ix+1,0,width-1);
   const q0=(top+left)*4,q1=(top+right)*4,q2=(bottom+left)*4,q3=(bottom+right)*4;
   if(source[q0+3]!==255||source[q1+3]!==255||source[q2+3]!==255||source[q3+3]!==255)continue;
   for(let c=0;c<3;c++){
    const lo=Math.min(source[q0+c],source[q1+c],source[q2+c],source[q3+c]),hi=Math.max(source[q0+c],source[q1+c],source[q2+c],source[q3+c]);
    const predicted=Math.round(rgb[at+c])||0;
    base[p+c]=0.3*base[p+c]+0.7*clamp(predicted,lo,hi);
   }
  }
 }
}
