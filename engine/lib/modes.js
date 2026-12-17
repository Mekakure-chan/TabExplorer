const modes=Object.freeze({
  fast:Object.freeze({label:'高速AI',patchSize:112,model:'esrgan-medium',note:'軽いAI＋輪郭保護で、速さを優先。初回は倍率ごとにモデル約2.8MBを読み込みます。'}),
  quality:Object.freeze({label:'高品質AI',patchSize:80,model:'esrgan-thick',note:'大きいAI＋輪郭保護で、画質を優先。初回は倍率ごとにモデル約29MB。画像と端末によって1〜2分以上かかる場合があります。'}),
  resize:Object.freeze({label:'輪郭保持',model:null,note:'輪郭や単色を保つ高品質補間。図形・文字・透過画像にも。AIの推測を加えません。'})
});
export function getMode(value) {
  if(!Object.hasOwn(modes,value))throw new Error('処理モードを選び直してください。');
  return modes[value];
}
export function modelPath(value,scale) {
  const mode=getMode(value);
  if(!mode.model||![2,3,4].includes(scale))throw new Error('対応していないAI設定です。');
  return `/models/${mode.model}-1.0.0/x${scale}/model.json`;
}
