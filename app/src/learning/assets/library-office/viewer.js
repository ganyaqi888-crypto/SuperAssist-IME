const status=document.querySelector('#status'), error=document.querySelector('#error'), frame=document.querySelector('#document');
let worker;
function fail(message){status.textContent='预览未完成';error.textContent=message;error.hidden=false;if(worker)worker.terminate();}
const timeout=setTimeout(()=>fail('文档处理超过 30 秒，请返回后使用其他兼容应用查看。'),30000);
try{
 const bytes=await (await fetch('/document')).arrayBuffer();
 const pictures=await (await fetch('/pictures')).json();
 worker=new Worker('./worker.js',{type:'module'});
 worker.onerror=()=>{clearTimeout(timeout);fail('本地排版引擎无法启动，请检查系统 WebView 是否可用。');};
 worker.onmessage=({data})=>{
  clearTimeout(timeout);worker.terminate();
  if(data.error){fail(data.error);return;}
  // The rendered document runs in an opaque sandbox: no parent access, external
  // resources, navigation permissions, forms, downloads, Android APIs or network.
  const csp='<meta http-equiv="Content-Security-Policy" content="default-src \'none\'; script-src \'unsafe-inline\'; style-src \'unsafe-inline\'; img-src data:; font-src data:; connect-src \'none\'; form-action \'none\'; base-uri \'none\'">';
  const blockLinks='<script>document.addEventListener("click",function(e){if(e.target.closest("a"))e.preventDefault()},true);<\/script>';
  const addPictures='<script>const pics='+JSON.stringify(pictures)+';const pages=document.querySelectorAll(".odr-page-outer");for(const p of pics){const page=pages[p.slide];if(!page)continue;const im=document.createElement("img");im.src=p.src;im.style.cssText="position:absolute;object-fit:fill;left:"+p.x+"in;top:"+p.y+"in;width:"+p.w+"in;height:"+p.h+"in;transform:rotate("+p.rotation+"deg)";page.appendChild(im)}<\/script>';
  frame.srcdoc=data.html.replace(/<head[^>]*>/i,'$&'+csp).replace('</body>',blockLinks+addPictures+'</body>');
  frame.hidden=false;
  status.textContent=data.truncated?'表格过大，仅预览前 2000 行 / 100 列 / 30000 格':'本地排版 · 上下滑动 · 复杂图表或缺失字体可能有差异';
 };
 worker.postMessage({bytes,name:new URLSearchParams(location.search).get('name'),width:innerWidth},[bytes]);
}catch(e){clearTimeout(timeout);fail('无法读取本地文档，请返回重试。');}
function fitFrame(){frame.style.height=Math.max(240,innerHeight-status.offsetHeight)+'px';}
window.addEventListener('resize',fitFrame);frame.addEventListener('load',fitFrame);fitFrame();
