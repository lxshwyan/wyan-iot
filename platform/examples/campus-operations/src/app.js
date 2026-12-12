import {createMock,sites} from './mock.mjs';
import {createScene} from './scene.js';
const api=createMock(),$=s=>document.querySelector(s),$$=s=>Array.from(document.querySelectorAll(s));
const esc=v=>String(v).replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const lookup=id=>api.devices.find(d=>d.id===id),building=id=>sites.find(b=>b.id===id);
const clock=t=>new Date(t).toLocaleTimeString('zh-CN',{hour12:false,hour:'2-digit',minute:'2-digit',second:'2-digit'});
const glyphs={
 links:'M5 18L12 6L19 18 M5 18H19 M12 4A2 2 0 1 1 11.99 4 M5 16A2 2 0 1 1 4.99 16 M19 16A2 2 0 1 1 18.99 16',expand:'M8 3H3V8 M16 3H21V8 M21 16V21H16 M8 21H3V16',rotate:'M20 8A8 8 0 1 0 21 15 M20 3V9H14',
 zoom:'M10 4A6 6 0 1 0 10.01 4 M14.5 14.5L21 21 M7 10H13 M10 7V13',
 home:'M3 11L12 4L21 11 M6 10V20H18V10',devices:'M3 4H10V11H3Z M14 4H21V11H14Z M3 15H10V21H3Z M14 15H21V21H14Z',
 online:'M2 12H7L10 5L14 19L17 12H22',alert:'M12 3L22 20H2Z M12 9V14 M12 17V17.3',
 pin:'M12 22C9 18 4 13 4 9A8 8 0 1 1 20 9C20 13 15 18 12 22Z M15 9A3 3 0 1 1 9 9A3 3 0 1 1 15 9',close:'M5 5L19 19 M19 5L5 19'};
const icon=name=>'<canvas class="glyph" aria-hidden="true" data-icon="'+name+'" width="40" height="40"></canvas>';
function icons(){for(const el of $$('canvas[data-icon]')){const c=el.getContext('2d');c.scale(40/24,40/24);c.strokeStyle=getComputedStyle(el).color;c.lineWidth=1.65;c.lineJoin=c.lineCap='round';c.stroke(new Path2D(glyphs[el.dataset.icon]));delete el.dataset.icon;}}
let nav='overview',site=null,level=1,chosen='',filter='全部',search='',page=1,dialogMode='',dialogId='',note='',period=30,returnAlert='',replay=null,toastTimer;
const dialog=$('#detail');
function notice(msg){$('#toast').textContent=msg;clearTimeout(toastTimer);toastTimer=setTimeout(()=>$('#toast').textContent='',2300);}
const mood=d=>api.status(d)==='告警'?'alarm':d.offline?'offline':'normal';
function severity(a){return '<span class="severity '+({高:'high',中:'mid',低:'low'}[a.severity])+'">'+a.severity+'优先</span>';}
function renderStats(){
 const c=api.counts(),cards=[['devices','在册设备',c.total,'台','4 栋建筑','all'],['online','在线设备',c.online,'台',(100*c.online/c.total).toFixed(1)+'%','online'],['alert','活动告警',c.active,'项',api.incidents.filter(a=>a.state==='待确认').length+' 待确认','active'],['pin','移动终端',c.mobile,'台','UWB / GNSS','mobile']];
 $('#stats').innerHTML=cards.map(([ico,label,n,u,note,key])=>'<button class="metric" data-stat="'+key+'"><span class="metric-label">'+icon(ico)+label+'</span><span class="metric-num"><strong>'+n+'</strong><small>'+u+'</small><span class="metric-note">'+note+'</span></span></button>').join('');icons();
}
function spark(canvas,values,threshold,showLimit=true,low=false){
 const r=canvas.getBoundingClientRect();if(!r.width||!r.height)return;
 const ratio=Math.min(2,devicePixelRatio||1);canvas.width=r.width*ratio;canvas.height=r.height*ratio;const ctx=canvas.getContext('2d');ctx.scale(ratio,ratio);
 const w=r.width,h=r.height,vs=values.filter(v=>v!=null);if(!vs.length)return;
 const min=Math.min(...vs,...(showLimit?[threshold]:[])),max=Math.max(...vs,...(showLimit?[threshold]:[])),pad=Math.max((max-min)*.15,.02);
 const y=v=>h-5-(v-min+pad)/(max-min+2*pad)*(h-10);
 if(showLimit){for(let i=1;i<4;i++){ctx.strokeStyle='#2d424d';ctx.beginPath();ctx.moveTo(0,h*i/4);ctx.lineTo(w,h*i/4);ctx.stroke();}
 ctx.setLineDash([4,4]);ctx.strokeStyle='#ab8259';ctx.beginPath();ctx.moveTo(0,y(threshold));ctx.lineTo(w,y(threshold));ctx.stroke();ctx.setLineDash([]);}
 const alarm=low?vs.at(-1)<threshold:vs.at(-1)>threshold;const color=alarm?'#ffc17c':'#76e1ce';
 const line=new Path2D();vs.forEach((v,i)=>i?line.lineTo(i*w/(vs.length-1),y(v)):line.moveTo(0,y(v)));
 const fill=new Path2D(line);fill.lineTo(w,h);fill.lineTo(0,h);fill.closePath();const g=ctx.createLinearGradient(0,0,0,h);g.addColorStop(0,alarm?'#d997513d':'#55ad9c55');g.addColorStop(1,'#13202900');ctx.fillStyle=g;ctx.fill(fill);
 ctx.strokeStyle=color;ctx.lineWidth=1.8;ctx.stroke(line);
}
function renderRail(){
 const active=api.incidents.filter(a=>a.state!=='已关闭');
 $('#queue').innerHTML=active.length?active.map(a=>'<button class="queue-row" data-alert="'+a.id+'"><span class="event-head">'+severity(a)+'<strong>'+a.title+'</strong></span><span class="muted-line"><span>'+building(lookup(a.device).site).name+' · '+a.device+' · '+a.state+'</span><time>'+clock(a.created).slice(0,5)+'</time></span></button>').join(''):'<p class="empty">当前告警已全部处理。</p>';
 $('#watch').innerHTML=['AC-07','PU-02','MT-03'].map((id,i)=>{const d=lookup(id);return '<button class="watch-row" data-device="'+id+'"><strong>'+d.name+'</strong><small>'+d.id+' · '+d.metric+'</small><span class="num '+(api.forDevice(id)?'amber':'')+'" data-reading="'+id+'"></span>'+(i===0?'<canvas id="mini-trend" aria-label="空压机最近三十分钟振动趋势"></canvas>':'')+'</button>';}).join('');
 updateReadings();
}
function updateReadings(){
 for(const el of $$('[data-reading]')){const d=lookup(el.dataset.reading);el.innerHTML=(api.value(d)??'—')+'<small>'+d.unit+'</small>';}
 const mini=$('#mini-trend'),ac=lookup('AC-07');if(mini)spark(mini,api.samples(ac),ac.limit,false);
 if(dialog.open&&dialogMode==='device'){const d=lookup(dialogId),graph=$('#trend');if(graph&&!d.offline)spark(graph,api.samples(d,Date.now(),period),d.limit,true,d.mobile);}
}
function mapFloor(id,n=1,sel=''){
 stopReplay();site=id?building(id):null;level=n;chosen=sel;
 $$('.scene-modes button').forEach(b=>b.setAttribute('aria-pressed',String(b.dataset.view===(site?'floor':'campus'))));
 $('#scene-title').textContent=site?site.name+' · 室内设备':'园区数字孪生';
 $('#scene-help').textContent=site?'点击点位查看设备':'点击建筑查看楼层';
 $('#links').hidden=!!site;const ctr=$('#floor-controls');ctr.hidden=!site;
 if(site)ctr.innerHTML='<select id="site-select" aria-label="选择建筑">'+sites.map(s=>'<option value="'+s.id+'" '+(s.id===id?'selected':'')+'>'+s.name+'</option>').join('')+'</select><select id="floor-select" aria-label="选择楼层">'+Array.from({length:site.floors},(_,i)=>'<option value="'+(i+1)+'" '+(i+1===level?'selected':'')+'>'+(i+1)+'F</option>').join('')+'</select>';
 scene.setSite(id,n,sel);
}
function stopReplay(){replay=null;$('#track-bar')?.remove();}
function startReplay(d){
 go('overview');mapFloor(d.site,d.floor,d.id);
 replay={id:d.id,seconds:0,playing:true,last:performance.now()};
 const bar=document.createElement('div');bar.id='track-bar';bar.className='track-bar';bar.innerHTML='<b>'+d.id+' 轨迹</b><button id="play">暂停</button><input aria-label="轨迹回放进度" id="seek" type="range" min="0" max="120" value="0"><span id="elapsed">0 / 120 秒</span><button id="end-track">结束</button>';
 $('.scene-foot').before(bar);scene.track(d.id,0);
}
function go(next,scope='全部'){
 nav=next;filter=scope;search='';page=1;stopReplay();
 $$('.mast nav button').forEach(b=>{if(b.dataset.nav===nav)b.setAttribute('aria-current','page');else b.removeAttribute('aria-current');});
 $('#title').textContent={overview:'园区运行态势',devices:'设备台账',alerts:'告警中心'}[nav];$('#overview').hidden=nav!=='overview';$('#records').hidden=nav==='overview';
 scene.visible(nav==='overview');if(nav==='overview'){renderRail();scene.setSite(site?.id??null,level,chosen);}else renderRecords(true);
}
function renderRecords(replace){
 const root=$('#records');
 if(replace){const isDevice=nav==='devices',filters=isDevice?['全部','在线','告警','离线','移动终端']:['全部','活动','待确认','处理中','已关闭'];
 root.innerHTML='<div class="record-tools"><h2>'+(isDevice?'园区设备':'现场事件')+'</h2>'+(isDevice?'<input id="search" type="search" aria-label="搜索设备" placeholder="名称、设备编号或建筑">':'')+'<select id="record-filter" aria-label="状态筛选">'+filters.map(f=>'<option '+(f===filter?'selected':'')+'>'+f+'</option>').join('')+'</select></div><div id="result"></div>';}
 const out=$('#result');
 if(nav==='alerts'){
 const rows=api.incidents.filter(a=>filter==='全部'||(filter==='活动'?a.state!=='已关闭':a.state===filter));
 out.innerHTML=rows.length?rows.map(a=>'<button class="event-row" data-alert="'+a.id+'">'+severity(a)+'<strong>'+a.title+'</strong><small>'+a.device+' · '+building(lookup(a.device).site).name+'</small><small>'+clock(a.created)+'</small><span class="state">'+a.state+' ›</span></button>').join(''):'<p class="empty">该状态下暂无告警。</p>';return;}
 const rows=api.devices.filter(d=>(filter==='全部'||filter==='移动终端'&&d.mobile||filter==='在线'&&!d.offline||filter===api.status(d))&&(d.id+' '+d.name+' '+building(d.site).name).toLowerCase().includes(search.toLowerCase().trim()));
 const pages=Math.max(1,Math.ceil(rows.length/10));page=Math.min(pages,page);
 out.innerHTML=rows.length?'<div class="table-frame"><table class="inventory"><thead><tr>'+['设备','编号','建筑 / 楼层','状态','最新读数',''].map(s=>'<th scope="col">'+s+'</th>').join('')+'</tr></thead><tbody>'+rows.slice((page-1)*10,page*10).map(d=>'<tr><td>'+d.name+'</td><td class="mono">'+d.id+'</td><td>'+building(d.site).name+' / '+d.floor+'F</td><td><i class="status-dot '+mood(d)+'"></i>'+api.status(d)+'</td><td class="mono">'+(api.value(d)??'—')+' '+d.unit+'</td><td><button aria-label="查看 '+d.id+' 详情" data-device="'+d.id+'">查看详情 ›</button></td></tr>').join('')+'</tbody></table></div><div class="pager"><span>共 '+rows.length+' 台 · '+page+' / '+pages+'</span><button id="prev" '+(page===1?'disabled':'')+'>上一页</button><button id="next" '+(page===pages?'disabled':'')+'>下一页</button></div>':'<p class="empty">没有匹配的设备，请调整名称或筛选条件。</p>';
}
function showDialog(mode,id){
 const fresh=!dialog.open;if(mode==='device'&&(dialogMode!=='device'||dialogId!==id))period=30;
 if(mode==='alert'&&(dialogMode!=='alert'||dialogId!==id))note='';
 dialogMode=mode;dialogId=id;
 const d=mode==='device'?lookup(id):lookup(api.incidents.find(a=>a.id===id).device);
 const a=mode==='alert'?api.incidents.find(a=>a.id===id):api.forDevice(id);
 let h='<div class="drawer-top"><span>'+(mode==='device'?'设备详情':'告警处置')+'</span><button class="icon-button" id="dismiss" aria-label="关闭详情">'+icon('close')+'</button></div>';
 if(mode==='device'){
 h+='<div class="drawer-id">'+d.id+'</div><h2>'+d.name+'</h2><span class="pill '+mood(d)+'"><i></i>'+api.status(d)+'</span><dl class="kv"><div><dt>所在位置</dt><dd>'+building(d.site).name+' / '+d.floor+'F</dd></div><div><dt>接入方式</dt><dd>'+d.protocol+'</dd></div></dl>';
 h+='<div class="detail-block"><div class="detail-title"><h3>'+d.metric+'</h3><select id="range" aria-label="趋势时间范围"><option value="30" '+(period===30?'selected':'')+'>近 30 分钟</option><option value="60" '+(period===60?'selected':'')+'>近 60 分钟</option></select></div>';
 h+=d.offline?'<p class="empty">设备离线，暂无读数。</p>':'<div class="reading '+(a?'amber':'')+'" data-reading="'+d.id+'"></div><canvas id="trend" aria-label="设备历史读数折线图"></canvas><div class="chart-times"><span>−'+period+' min</span><span>阈值 '+d.limit+' '+d.unit+'</span><span>现在</span></div>';h+='</div>';
 if(a)h+='<div class="detail-block"><h3>关联告警</h3><span>'+severity(a)+'　'+a.title+'</span><div class="action-row"><button class="btn" data-alert="'+a.id+'">进入告警处置 →</button></div></div>';
 h+='<div class="action-row"><button class="btn-alt" id="locate">在楼层中定位</button>'+(d.mobile?'<button class="btn-alt" id="track">回放模拟轨迹</button>':'')+(returnAlert?'<button class="btn-alt" data-alert="'+returnAlert+'">返回事件</button>':'')+'</div>';
 }else{
 h+='<div class="drawer-id">'+a.id+'</div><h2>'+a.title+'</h2><span>'+severity(a)+'　'+a.state+'</span><dl class="kv"><div><dt>关联设备</dt><dd>'+d.name+' · '+d.id+'</dd></div><div><dt>位置</dt><dd>'+building(d.site).name+' / '+d.floor+'F</dd></div><div><dt>触发条件</dt><dd>'+d.metric+' '+(d.mobile?'低于':'高于')+' '+d.limit+' '+d.unit+'</dd></div><div><dt>触发时间</dt><dd class="mono">'+clock(a.created)+'</dd></div></dl><button class="btn-alt" id="from-alert">查看设备与趋势 ›</button>';
 h+='<div class="detail-block"><h3>处置记录</h3><ol class="event-log">'+a.history.map(e=>'<li><time>'+clock(e.when)+'</time><span>'+esc(e.label)+'</span></li>').join('')+'</ol></div>';
 if(a.state==='待确认')h+='<div class="action-row"><button class="btn" id="ack">确认并开始处理</button></div>';
 if(a.state==='处理中')h+='<div class="detail-block"><label for="note">处理说明</label><textarea id="note" maxlength="160" placeholder="记录排查结果和处理措施">'+esc(note)+'</textarea><div class="action-row"><button class="btn" id="close-event" '+(!note.trim()?'disabled':'')+'>模拟复测并关闭</button></div></div>';
 }
 $('#detail-content').innerHTML=h;icons();if(fresh)dialog.showModal();dialog.scrollTop=0;updateReadings();
 if(!fresh)$('#dismiss').focus({preventScroll:true});
}
function changedIncident(action){
 const a=api.incidents.find(i=>i.id===dialogId);if(!api.update(a.id,action,note))return;
 renderStats();renderRail();if(nav!=='overview')renderRecords(false);scene.refresh();showDialog('alert',a.id);
}
const scene=createScene($('#stage'),api,id=>mapFloor(id),id=>{returnAlert='';showDialog('device',id);});
for(const [id,ico] of [['expand','expand'],['links','links'],['rot','rotate'],['zoom','zoom'],['home','home']])$('#'+id).innerHTML=icon(ico);
document.addEventListener('click',e=>{
 const b=e.target.closest('button');if(!b)return;
 if(b.dataset.nav){go(b.dataset.nav);return;}
 if(b.dataset.stat){const k=b.dataset.stat;go(k==='active'?'alerts':'devices',({active:'活动',all:'全部',mobile:'移动终端',online:'在线'})[k]);return;}
 if(b.dataset.view){mapFloor(b.dataset.view==='campus'?null:site?.id??'A2');return;}
 if(b.dataset.alert){returnAlert='';showDialog('alert',b.dataset.alert);return;}
 if(b.dataset.device){returnAlert='';showDialog('device',b.dataset.device);return;}
 switch(b.id){
 case 'dismiss':dialog.close();break;
 case 'from-alert':{const a=api.incidents.find(i=>i.id===dialogId);returnAlert=a.id;showDialog('device',a.device);break;}
 case 'locate':{const d=lookup(dialogId);dialog.close();go('overview');mapFloor(d.site,d.floor,d.id);$('#stage').focus();break;}
 case 'track':{const d=lookup(dialogId);dialog.close();startReplay(d);$('#stage').focus();break;}
 case 'ack':changedIncident('ack');break;case 'close-event':changedIncident('close');break;
 case 'prev':page--;renderRecords(false);break;case 'next':page++;renderRecords(false);break;
 case 'links':b.setAttribute('aria-pressed',String(scene.toggleLinks()));break;
 case 'rot':scene.rotate();break;case 'zoom':scene.zoom();break;case 'home':scene.reset();break;
 case 'play':if(replay){replay.playing=!replay.playing;if(replay.seconds>=120)replay.seconds=0;replay.last=performance.now();b.textContent=replay.playing?'暂停':'继续';}break;
 case 'end-track':mapFloor(site.id,level,chosen);break;
 case 'expand':{const op=document.fullscreenElement?document.exitFullscreen?.():document.documentElement.requestFullscreen?.();if(op)op.catch(()=>notice('当前窗口不支持全屏，可用浏览器全屏查看。'));else notice('可使用浏览器的全屏模式。');break;}
 }
});
document.addEventListener('change',e=>{const t=e.target;if(t.id==='site-select')mapFloor(t.value);if(t.id==='floor-select')mapFloor(site.id,Number(t.value));if(t.id==='record-filter'){filter=t.value;page=1;renderRecords(false);}if(t.id==='range'){period=Number(t.value);showDialog('device',dialogId);$('#range').focus();}});
document.addEventListener('input',e=>{const t=e.target;if(t.id==='note'){note=t.value;$('#close-event').disabled=!note.trim();}
 if(t.id==='search'){search=t.value;page=1;renderRecords(false);}if(t.id==='seek'&&replay){replay.seconds=Number(t.value);replay.last=performance.now();scene.track(replay.id,replay.seconds);$('#elapsed').textContent=Math.round(replay.seconds)+' / 120 秒';}});
dialog.addEventListener('click',e=>{if(e.target===dialog&&e.clientX<dialog.getBoundingClientRect().left)dialog.close();});
dialog.addEventListener('close',()=>{dialogMode='';dialogId='';note='';returnAlert='';});
function tick(){
 const d=new Date();$('#clock').textContent=clock(d);$('#day').textContent=[d.getFullYear(),String(d.getMonth()+1).padStart(2,'0'),String(d.getDate()).padStart(2,'0')].join('.');
 if(replay){const t=performance.now();if(replay.playing){replay.seconds=Math.min(120,replay.seconds+(t-replay.last)/1000);if(replay.seconds>=120){replay.playing=false;$('#play').textContent='重播';}scene.track(replay.id,replay.seconds);$('#seek').value=replay.seconds;$('#elapsed').textContent=Math.round(replay.seconds)+' / 120 秒';}replay.last=t;}
 updateReadings();
}
renderStats();renderRail();icons();tick();setInterval(()=>{if(!document.hidden)tick();},1000);
window.addEventListener('resize',updateReadings);
