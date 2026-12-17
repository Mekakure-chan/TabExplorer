export const MAX_EDGE = 4096;
export const MAX_PIXELS = 16_000_000;
const MAX_BATCH_PIXELS = 32_000_000;
const MIN_SCALE = 2;

export function detectImageType(bytes) {
  if ([137,80,78,71,13,10,26,10].every((byte, i) => bytes[i] === byte)) return 'image/png';
  if (bytes[0] === 0xff && bytes[1] === 0xd8 && bytes[2] === 0xff) return 'image/jpeg';
  const tag = offset => String.fromCharCode(...bytes.subarray(offset, offset + 4));
  if (tag(0) === 'RIFF' && tag(8) === 'WEBP') return 'image/webp';
  return null;
}

export function matchesSettings(image, scale, method) {
  return !!image.result && image.resultScale === scale && image.resultMethod === method;
}

/**
 * @template {{result?: unknown, resultScale?: number, resultMethod?: string}} T
 * @param {T[]} images
 * @param {number} scale
 * @param {string} method
 */
export function pendingImages(images, scale, method) {
  return images.filter(image => !matchesSettings(image, scale, method));
}

export function validateBatch(images, scale) {
  let pixels=0;
  for(const image of images){const size=outputDimensions(image.width,image.height,scale);pixels+=size.width*size.height;}
  if(pixels>MAX_BATCH_PIXELS)throw new Error('出力の合計が3,200万画素を超えます。倍率を下げるか、画像を減らしてください。');
}
export function outputDimensions(width, height, scale) {
  if (![width, height, scale].every(Number.isFinite) || width < 1 || height < 1 || ![2,3,4].includes(scale)) throw new Error('画像サイズまたは倍率が不正です。');
  const w = width * scale, h = height * scale;
  if (Math.max(w,h) > MAX_EDGE || w*h > MAX_PIXELS) throw new Error('出力サイズの上限を超えます。倍率を下げてください。');
  return {width:w,height:h};
}
export function validateInput(width, height, bytes) {
  if (bytes > 20*1024*1024) throw new Error('1枚20MBまでの画像を選んでください。');
  if (!width || !height || Math.max(width,height)>2048) throw new Error('入力は長辺2,048pxまでです。小さくした画像を選んでください。');
  if (width * height * MIN_SCALE ** 2 > MAX_PIXELS) throw new Error('2倍でも出力が1,600万画素を超えます。画像を小さくして追加してください。');
}
export function validateInputBatch(images, width, height) {
  const pixels = images.reduce((total, image) => total + image.width * image.height, width * height);
  if (pixels > 12_000_000) throw new Error('合計1,200万画素を超えます。画像を分けて追加してください。');
  if (pixels * MIN_SCALE ** 2 > MAX_BATCH_PIXELS) throw new Error('2倍でも合計出力が3,200万画素を超えます。画像を分けて処理してください。');
}
export function adjustPixels(data, brightness, warmth) {
  const light = brightness * 2.55, warm = warmth * 1.2;
  for (let i=0;i<data.length;i+=4) {
    data[i] += light+warm; data[i+1] += light; data[i+2] += light-warm;
  }
  return data;
}
export function outputName(name, scale, type) {
  const stem = name.replace(/\.[^.]+$/, '').replace(/[<>:"/\\|?*\x00-\x1f]/g,'_') || 'image';
  const suffix = `_sumi_${scale}x.${type==='image/jpeg'?'jpg':type==='image/webp'?'webp':'png'}`;
  // Reserve space for the ZIP collision suffix " (10)" on 255-byte file systems.
  const limit = 255 - suffix.length - 5;
  const encoder = new TextEncoder();
  let safe = /^(con|prn|aux|nul|com[1-9¹²³]|lpt[1-9¹²³]) *\./i.test(stem) ? '_' : '';
  let bytes = safe.length;
  for (const char of stem) {
    bytes += encoder.encode(char).length;
    if (bytes > limit) break;
    safe += char;
  }
  return safe + suffix;
}
