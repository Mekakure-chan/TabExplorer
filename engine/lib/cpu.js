// CPU convolution for the bundled models. Four output channels at a time.
// Generate the two small loops from fixed instructions only. No input, file
// name, model or downloaded data is ever incorporated into executable code.
// SIMD encoding: https://github.com/WebAssembly/simd/blob/main/proposals/simd/BinarySIMD.md
const vector = opcode => [0xfd, ...uleb(opcode)];
function uleb(value) {
  return value < 128 ? [value] : [(value & 127) | 128, ...uleb(value >>> 7)];
}
const sized = bytes => [...uleb(bytes.length), ...bytes];
const section = (id, bytes) => [id, ...sized(bytes)];
const get = n => [0x20, n], set = n => [0x21, n];
const promote = vector(0x5f), demote = vector(0x5e);
const multiply = vector(0xf2), add = vector(0xf0);
const loadPair = offset => [...vector(0x5d), 2, offset, ...promote];
const storePair = offset => [...demote, ...vector(0x5b), 2, offset, 0];
const i32add = 0x6a, i32lt = 0x49, end = 0x0b;

// For each consecutive input value, accumulate four channels of output
// for either one pixel (at the edge) or four pixels sharing the weights.
// Use double multiply and add, rounding back to float on every accumulation
// just like the original JS writing into Float32Array. No reassociation/FMA.
function dot(pixels) {
  // Function arguments are byte addresses/strides in private WASM memory.
  const x=0, w=1, y=2, stop=3, dx=4, dy=5;
  const a=6, b=7, v=8, sums=9;
  const code = [1, 3+2*pixels, 0x7b]; // one group of v128 locals
  const address = (base, step, p) => {
    code.push(...get(base));
    for(let i=0;i<p;i++) code.push(...get(step), i32add);
  };
  for(let i=0;i<2*pixels;i++){
    address(y,dy,i>>1);
    code.push(...loadPair((i&1)*8), ...set(sums+i));
  }
  code.push(0x03,0x40, // loop, no return value
    ...get(w), ...loadPair(0), ...set(a),
    ...get(w), ...loadPair(8), ...set(b));
  for(let p=0;p<pixels;p++){
    address(x,dx,p);
    code.push(0x2a,2,0,0xbb, ...vector(0x14), ...set(v)); // f32.load -> f64x2.splat
    for(let lane=0;lane<2;lane++){
      const s=sums+2*p+lane;
      code.push(...get(s), ...get(v), ...get(lane?b:a), ...multiply,
        ...add, ...demote, ...promote, ...set(s));
    }
  }
  code.push(...get(w), ...get(dy), i32add, ...set(w),
    ...get(x), 0x41,4, i32add, ...set(x),
    ...get(x), ...get(stop), i32lt, 0x0d,0, end);
  for(let i=0;i<2*pixels;i++){
    address(y,dy,i>>1);
    code.push(...get(sums+i), ...storePair((i&1)*8));
  }
  return sized([...code,end]);
}

export async function makeConvolution(){
  const bytes=Uint8Array.from([
    0,97,115,109,1,0,0,0,
    ...section(1,[1,0x60,6,...Array(6).fill(0x7f),0]),
    ...section(3,[2,0,0]),
    ...section(5,[1,1,1,...uleb(1024)]), // grow on demand, at most 64 MiB
    ...section(7,[3,1,109,2,0, 1,115,0,0, 1,113,0,1]), // m, s, q
    ...section(10,[2,...dot(1),...dot(4)])
  ]);
  const {instance}=await WebAssembly.instantiate(bytes);
  const {m:memory,s:single,q:quad}=instance.exports;
  return function convolve(input,weights,bias,width,height,ic,oc,k){
    const length=width*height*oc, kernel=input.length, result=kernel+weights.length;
    const total=result+length;
    if(total>16777216) return null;
    const extra=total*4-memory.buffer.byteLength;
    if(extra>0) memory.grow(Math.ceil(extra/65536));
    const data=new Float32Array(memory.buffer,0,total);
    data.set(input);
    data.set(weights,kernel);
    data.fill(0,result);
    const radius=k>>1, dx=ic*4, dy=oc*4;
    for(let row=0;row<height;row++){
      for(let kr=Math.max(0,radius-row);kr<Math.min(k,height-row+radius);kr++){
        const rowStart=(row+kr-radius)*width;
        for(let col=0;col<width;){
          const four=col>=radius && col+3+radius<width;
          const left=Math.max(0,radius-col), right=Math.min(k,width-col+radius);
          const src=(rowStart+col+left-radius)*dx;
          const stop=src+(right-left)*dx;
          const filter=kernel+(kr*k+left)*ic*oc;
          const dst=result+(row*width+col)*oc;
          const inner=four?quad:single;
          for(let channel=0;channel<oc;channel+=4){
            inner(src,(filter+channel)*4,(dst+channel)*4,stop,dx,dy);
          }
          col+=four?4:1;
        }
      }
    }
    // TF owns the result. Scratch space is reused on the next layer.
    const output=data.slice(result);
    if(bias) for(let i=0;i<length;i+=oc){
      for(let c=0;c<oc;c++) output[i+c]+=bias[c];
    }
    return output;
  };
}

// Limit the replacement to the linear, single-image layers used by SUMI.
// Other shapes, browsers without SIMD, and memory pressure use stock TFJS.
function unit(value){
  return value == null || value===1 ||
    (Array.isArray(value) && value.length===2 && value.every(x=>x===1));
}
function apply(args,conv){
  const {inputs:{x,filter,bias},attrs,backend}=args;
  if(x.dtype!=='float32' || filter.dtype!=='float32' ||
     x.shape.length!==4 || filter.shape.length!==4 ||
     attrs.dataFormat!=='NHWC' || (attrs.activation && attrs.activation!=='linear') ||
     !unit(attrs.strides) || !unit(attrs.dilations)) return null;
  const [batch,h,w,ic]=x.shape, [k,kw,channels,oc]=filter.shape;
  if(batch!==1 || ic!==channels || !w || !h || !ic || !oc || oc%4 ||
     ![1,3,5].includes(k) || kw!==k ||
     !(attrs.pad==='same' || (attrs.pad==='valid' && k===1))) return null;
  const values=t=>backend.data.get(t.dataId).values;
  const a=values(x), b=values(filter), c=bias && values(bias);
  if(!(a instanceof Float32Array) || !(b instanceof Float32Array) ||
     a.length!==h*w*ic || b.length!==k*k*ic*oc ||
     (bias && (bias.dtype!=='float32' || !(c instanceof Float32Array) ||
       c.length!==oc || bias.shape[bias.shape.length-1]!==oc))) return null;
  const out=conv(a,b,c,w,h,ic,oc,k);
  return out && backend.makeTensorInfo([1,h,w,oc],'float32',out);
}

// Each image lives in a dedicated WebView. Also restore the registry explicitly
// on disposal so its scratch memory need not survive PNG encoding.
export async function enableCpu(tf,notify){
  let conv;
  try {conv=await makeConvolution();} catch {return ()=>{};}
  const originals=[];
  let used=false;
  for(const name of ['Conv2D','FusedConv2D']){
    const original=tf.getKernel(name,'cpu');
    if(!original) continue;
    originals.push(original);
    tf.registerKernel({...original,kernelFunc(args){
      if(conv){
        let result;
        try {result=apply(args,conv);} catch {conv=null;}
        if(result){
          if(!used){used=true;notify();}
          return result;
        }
      }
      return original.kernelFunc(args);
    }});
  }
  return ()=>{
    conv=null;
    for(const config of originals) tf.registerKernel(config);
  };
}
