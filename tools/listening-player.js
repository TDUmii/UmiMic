const $=s=>document.getElementById(s), deck=Array.from(document.querySelectorAll(".mode")), cv=$('wave'), brush=cv.getContext('2d'), range=$('progress');
let ac=null, buffers=null, outputs=[], playing=false, preparing=false, offset=0, start=0, selected=0, raf=0;
let mode=0;
const strength=$('strength'), isTone=!!strength;
const colors=isTone?['#61e8ba','#ffbf85','#c2adff']:['#ffbf85','#61e8ba'];
const dur=payload.duration, maximum=Math.max(...payload.shapes.flat(),.001);
const label=s=>'0:'+Math.floor(s).toString().padStart(2,'0')+'.'+Math.floor(s*10%10);
$('length').textContent=label(dur);range.max=String(dur);$('gain').textContent=payload.gain+'%';
function time(){return playing?Math.min(dur,Math.max(0,ac.currentTime-start)):offset}
function draw(){
 const w=cv.clientWidth,h=cv.clientHeight,dpr=window.devicePixelRatio||1;
 if(cv.width!==Math.round(w*dpr)||cv.height!==Math.round(h*dpr)){cv.width=Math.round(w*dpr);cv.height=Math.round(h*dpr)}
 brush.setTransform(dpr,0,0,dpr,0,0);brush.clearRect(0,0,w,h);
 const curve=payload.shapes[selected], now=time(), pos=now/dur*w, step=w/curve.length;
 brush.fillStyle='#354348';brush.fillRect(0,h/2,w,1);
 for(let i=0;i<curve.length;i++){
   const x=(i+.5)*step, a=Math.max(1,(h-8)*Math.pow(curve[i]/maximum,.63));
   brush.globalAlpha=x < pos ? .97 : .53;brush.fillStyle=colors[mode];
   brush.fillRect(x-step*.32,(h-a)/2,Math.max(1,step*.64),a)
 }
 brush.globalAlpha=1;brush.fillStyle='#f7ffff';brush.fillRect(Math.min(w-2,pos),2,2,h-4);
 range.value=String(now);range.setAttribute('aria-valuetext',now.toFixed(1)+' giây');$('position').textContent=label(now);
}
function tick(){
 if(!playing)return;
 if(time()>=dur){
  halt();offset=dur;
  if($('loop')?.getAttribute('aria-pressed')==='true')begin();else update();
  return
 }
 draw();raf=requestAnimationFrame(tick)
}
function update(){
 deck.forEach((b,i)=>b.setAttribute('aria-pressed',String(i===mode)));
 $('playLabel').textContent=playing?'Tạm dừng':offset>=dur?'Phát lại':'Phát';
 $('symbol').setAttribute('d',playing?'M3 1H7V15H3Z M10 1H14V15H10Z':'M3 1L15 8 3 15Z');
 $('state').textContent=deck[mode].textContent.trim()+(isTone&&mode?' · '+strength.value+'%':'');
 $('state').style.color=colors[mode];
 if(isTone){
  strength.disabled=!mode;
  strength.style.accentColor=colors[mode];
  $('amount').textContent=mode?strength.value+'%':'—';
  $('strengthName').textContent=['Hiệu ứng','Độ ấm','Độ trầm'][mode];
  $('hint').textContent=['Giữ nguyên cao độ và màu giọng sau khi lọc ồn.',
     'Giọng đầy và dịu hơn, cao độ vẫn giữ nguyên.',
     'Hạ cao độ phần có giọng, giữ nhịp nói và các phụ âm.'][mode];
 }
 draw();
}
function halt(){
 if(!playing)return;
 offset=time();playing=false;cancelAnimationFrame(raf);
 for(const pair of outputs){try{pair.src.stop()}catch{} pair.src.disconnect();pair.gain.disconnect()}
 outputs=[];update()
}
function begin(){
 if(offset>=dur)offset=0;
 const stamp=ac.currentTime+.018;
 outputs=buffers.map((buffer,i)=>{
  const src=ac.createBufferSource(),gain=ac.createGain();src.buffer=buffer;gain.gain.value=selected===i?1:0;
  src.connect(gain);gain.connect(ac.destination);src.start(stamp,offset);return {src,gain}
 });
 start=stamp-offset;playing=true;update();tick()
}
async function play(){
 if(preparing)return;
 if(playing){halt();return}
 preparing=true;
 try{
  ac=ac||new AudioContext();await ac.resume();
  if(!buffers){buffers=await Promise.all(payload.samples.map(s=>ac.decodeAudioData(Uint8Array.from(atob(s),c=>c.charCodeAt(0)).buffer)))}
  begin()
 }catch(e){$('state').textContent='Không mở được âm thanh';console.error(e)}
 finally{preparing=false}
}
function select(index){
 mode=index;
 selected=isTone?(mode&&+strength.value?(mode-1)*4+Number(strength.value)/25:0):index;
 if(playing)outputs.forEach(({gain},i)=>{
  const t=ac.currentTime, p=gain.gain;
  p.cancelScheduledValues(t);p.setValueAtTime(p.value,t);p.linearRampToValueAtTime(i===selected?1:0,t+.021)
 });
 update()
}
function seek(s){
 const resume=playing;
 halt();offset=Math.max(0,Math.min(s,dur));if(resume&&offset<dur)begin();else update()
}
deck.forEach((b,i)=>b.onclick=()=>select(i));$('play').onclick=play;$('reset').onclick=()=>seek(0);
if(isTone)strength.addEventListener('input',()=>select(mode));
if($('loop'))$('loop').onclick=()=>{const b=$('loop');b.setAttribute('aria-pressed',String(b.getAttribute('aria-pressed')!=='true'))};
range.addEventListener('input',()=>seek(+range.value));window.addEventListener('resize',draw);
window.addEventListener('pagehide',halt);update();
