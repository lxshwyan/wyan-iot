// Coordinates are metres in a fictional park. This adapter has no network or persistence.
export const sites = [
  {id:'A1',name:'智造车间',x:-18,z:-14,w:37,d:18,h:7,floors:2},
  {id:'A2',name:'动力中心',x:26,z:-13,w:22,d:16,h:6,floors:2},
  {id:'B1',name:'研发楼',x:-30,z:15,w:20,d:13,h:11,floors:3},
  {id:'B2',name:'物流中心',x:5,z:17,w:29,d:13,h:6.5,floors:2},
];
const specs=[
 ['AC','空压机','振动速度','mm/s',3.1,7.1],['PU','循环水泵','出口压力','MPa',.56,.85],
 ['AH','空调机组','送风温度','°C',19,28],['AG','巡检终端','电池电量','%',78,20],
 ['MT','加工主轴','轴承温度','°C',41,65],['CV','输送机','电机电流','A',12.3,18],
];
const deviceSites=['A2','A2','B1','B2','A1','B2'];
const seeds=[['AC-07','振动超限','高',16],['MT-03','轴承温度偏高','中',32],['AG-05','巡检终端低电量','低',54]];
const round=(x,n)=>Number(x.toFixed(n));
export function createMock(now=Date.now()) {
  const started=now;
  const devices=specs.flatMap(([prefix,type,metric,unit,base,limit],k)=>Array.from({length:8},(_,i)=>{
    const site=sites.find(s=>s.id===deviceSites[k]);
    const id=prefix+'-'+String(i+1).padStart(2,'0');
    return {id,name:type+' '+String(i+1).padStart(2,'0'),type,metric,unit,base,limit,site:site.id,
      floor:i%site.floors+1,index:k*8+i,offline:['PU-08','CV-08'].includes(id),
      mobile:prefix==='AG',protocol:prefix==='AG'?'UWB / GNSS':k%2?'Modbus TCP':'MQTT',
      x:(i%4-1.5)*5+(k%2?1:-1),z:(Math.floor(i/4)-.5)*5+(k%2?1:-1)};
  }));
  const incidents=seeds.map(([id,title,severity,age],i)=>({id:'EV-'+(3107-i),device:id,title,severity,
    created:started-age*60000,state:'待确认',history:[{when:started-age*60000,label:'规则触发'}]}));
  const forDevice=id=>incidents.find(a=>a.device===id && a.state!=='已关闭');
  function status(d){return d.offline?'离线':forDevice(d.id)?'告警':'正常';}
  function value(d,t=Date.now()) {
    if(d.offline) return null;
    const f=(t-started)/60000+d.index;
    const faulty=incidents.find(a=>a.device===d.id && t>=a.created && (!a.closed || t<a.closed));
    const v=faulty?(d.mobile?14:d.limit*1.18):d.base;
    return round(v*(1+.023*Math.sin(f*1.8)+.034*Math.cos(f*3.1)),d.unit==='MPa'?2:1);
  }
  function position(d,t=Date.now()) {
    if(!d.mobile)return {x:d.x,z:d.z};
    const u=(t-started)/27000+d.index*.8;
    return {x:Math.sin(u)*10,z:Math.sin(u*2)*2.8};
  }
  function update(id,action,note='',when=Date.now()){
    const item=incidents.find(a=>a.id===id);
    if(!item)return false;
    if(action==='ack' && item.state==='待确认'){item.state='处理中';item.history.push({when,label:'值班员已确认'});return true;}
    if(action==='close' && item.state==='处理中' && note.trim()){
      item.state='已关闭';item.closed=when;item.history.push({when,label:note.trim().slice(0,160)});return true;
    }return false;
  }
  return {devices,incidents,status,value,position,update,forDevice,started,
    samples(d,end=Date.now(),minutes=30){return Array.from({length:65},(_,i)=>value(d,end-(64-i)*minutes*60000/64));},
    counts(){const active=incidents.filter(a=>a.state!=='已关闭').length;
      return {total:devices.length,online:devices.filter(d=>!d.offline).length,active,mobile:devices.filter(d=>d.mobile).length};}};
}
