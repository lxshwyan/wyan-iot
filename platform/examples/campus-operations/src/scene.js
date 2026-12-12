import * as T from 'three';
import {campus,interior} from './model.js';
import {sites} from './mock.mjs';

function ridgeGeometry(){
  const shape=new T.Shape();shape.moveTo(-.5,-.5);shape.lineTo(.5,-.5);shape.lineTo(0,.5);shape.closePath();
  return new T.ExtrudeGeometry(shape,{depth:1,bevelEnabled:false}).translate(0,0,-.5);
}

// A common camera and marker projection keep indoor selection usable without a GPU.
export function createScene(host,api,onSite,onDevice){
  let canvas=host.querySelector('canvas'),renderer;
  try{
    renderer=new T.WebGLRenderer({canvas,antialias:true,alpha:true,powerPreference:'low-power'});
    renderer.setPixelRatio(Math.min(devicePixelRatio||1,1.65));renderer.setClearColor(0,0);
    renderer.shadowMap.enabled=true;renderer.shadowMap.type=T.PCFSoftShadowMap;
    renderer.shadowMap.autoUpdate=false;
  }catch{const replacement=canvas.cloneNode(false);canvas.replaceWith(replacement);canvas=replacement;}
  const ctx=renderer?null:canvas.getContext('2d');
  const signalCanvas=host.querySelector('#signal-field'),sig=signalCanvas.getContext('2d');
  let links=true;
  const world=new T.Scene(),camera=new T.OrthographicCamera(-80,80,65,-65,.1,700);
  const hemi=new T.HemisphereLight('#ecfaff','#7192aa',2.05);world.add(hemi);
  const sun=new T.DirectionalLight('#ffedcf',2.5);sun.position.set(-40,85,36);sun.castShadow=true;
  Object.assign(sun.shadow.camera,{left:-71,right:71,top:73,bottom:-73,far:230});sun.shadow.mapSize.set(1536,1536);
  sun.shadow.normalBias=.13;sun.shadow.bias=-.0002;world.add(sun);
  const rim=new T.DirectionalLight('#75c6ee',1.15);rim.position.set(48,26,-48);world.add(rim);
  const geom={box:new T.BoxGeometry(),cylinder:new T.CylinderGeometry(.5,.5,1,20),tree:new T.IcosahedronGeometry(.54,0),gable:ridgeGeometry()};
  const material=new T.MeshStandardMaterial({roughness:.82,metalness:.13});
  const shadow=new T.Mesh(new T.PlaneGeometry(500,500),new T.ShadowMaterial({opacity:.27}));shadow.rotation.x=-Math.PI/2;shadow.position.y=-2.4;shadow.receiveShadow=true;world.add(shadow);
  const grid=new T.GridHelper(420,70,'#2c5060','#34525d');grid.position.y=-2.42;grid.material.transparent=true;grid.material.opacity=.32;world.add(grid);
  const root=new T.Group();world.add(root);
  const tmp=new T.Object3D(),projected=new T.Vector3(),labelLayer=host.querySelector('#markers');
  const pinLayer=new T.Group();world.add(pinLayer);
  const ringGeo=new T.RingGeometry(.7,1,32),diskGeo=new T.CircleGeometry(.39,20),trailMaterial=new T.LineBasicMaterial({color:'#8befe4'});
  const pinMaterials=new Map();function pinMat(color){if(!pinMaterials.has(color))pinMaterials.set(color,new T.MeshBasicMaterial({color,side:T.DoubleSide}));return pinMaterials.get(color);}
  let width=1,height=1,angle=.59,zoom=1,site=null,floor=1,items=[],labels=[],meshGroups=[],selected='',dirty=true,drag=null;
  let frame=0,last=0,trail=null,trackSeconds=null,active=true,lost=false,reduced=matchMedia('(prefers-reduced-motion:reduce)').matches;
  function projection(x,y,z){projected.set(x,y,z).project(camera);return [(projected.x+1)*width/2,(1-projected.y)*height/2];}
  function resize(){
    const rect=host.getBoundingClientRect();if(!rect.width||!rect.height)return;
    width=rect.width;height=rect.height;
    const sd=Math.min(devicePixelRatio||1,1.5);signalCanvas.width=Math.round(width*sd);signalCanvas.height=Math.round(height*sd);sig.setTransform(sd,0,0,sd,0,0);
    if(renderer)renderer.setSize(width,height,false);
    else{const dpr=Math.min(devicePixelRatio||1,1.5);canvas.width=width*dpr;canvas.height=height*dpr;ctx.setTransform(dpr,0,0,dpr,0,0);}
    dirty=true;positionCamera();
  }
  function positionCamera(){
    const w=site?site.w+5:110,d=site?site.d+5:72,h=site?3:14;
    const east=Math.sin(angle),south=Math.cos(angle),elevation=site?.81:.56;
    const spanX=Math.abs(w*south)+Math.abs(d*east);
    const spanY=(Math.abs(w*east)+Math.abs(d*south))*Math.sin(elevation)+h*Math.cos(elevation);
    const fit=Math.max(spanX/(width/height)*1.13,spanY*(width>600&&!site?1.04:1.18))/(2*zoom);
    camera.left=-fit*width/height;camera.right=-camera.left;camera.top=fit;camera.bottom=-fit;
    const target=site?.7:3;
    camera.position.set(190*east*Math.cos(elevation),target+190*Math.sin(elevation),190*south*Math.cos(elevation));
    camera.lookAt(0,target,0);camera.updateProjectionMatrix();camera.updateMatrixWorld();
    document.querySelector('#needle').style.transform='rotate('+(-angle)+'rad)';dirty=true;
  }
  function meshBuild(){
    for(const m of meshGroups){root.remove(m);m.dispose();}meshGroups=[];
    if(!renderer)return;
    for(const [type,geometry] of Object.entries(geom)){
      const list=items.filter(i=>i.type===type);if(!list.length)continue;
      const group=new T.InstancedMesh(geometry,material,list.length);
      list.forEach((v,i)=>{tmp.position.set(v.x,v.y,v.z);tmp.scale.set(v.w,v.h,v.d);tmp.rotation.set(0,v.angle,0);tmp.updateMatrix();
        group.setMatrixAt(i,tmp.matrix);group.setColorAt(i,new T.Color(v.color));});
      group.castShadow=true;group.receiveShadow=true;group.computeBoundingSphere();root.add(group);meshGroups.push(group);
    }
    renderer.shadowMap.needsUpdate=true;
  }
  function addMarker(id,text,x,y,z,tone,action,moving=false,compact=false){
    const anchor=document.createElement('button');anchor.type='button';anchor.className='map-mark '+tone+(compact?' compact':'');
    anchor.setAttribute('aria-label',text);anchor.title=text;anchor.textContent=text;
    anchor.onclick=action;labelLayer.append(anchor);
    const group=new T.Group();const color=tone==='alarm'?'#f6b255':tone==='offline'?'#adb5b8':'#69e0d5';
    const ring=new T.Mesh(ringGeo,pinMat(color)),disk=new T.Mesh(diskGeo,pinMat(color));
    ring.rotation.x=disk.rotation.x=-Math.PI/2;ring.scale.setScalar(site?.55:1.25);disk.scale.setScalar(site?.55:1.25);
    group.add(ring,disk);pinLayer.add(group);
    labels.push({id,anchor,x,y,z,group,moving,compact});
  }
  function clearTrail(){if(trail){world.remove(trail);trail.geometry.dispose();trail=null;}}
  function rebuild(){
    labelLayer.replaceChildren();labels=[];pinLayer.clear();clearTrail();
    items=site?interior(site,floor):campus();meshBuild();
    if(site){
      const ds=api.devices.filter(d=>d.site===site.id&&d.floor===floor);
      ds.forEach(d=>addMarker(d.id,d.id,d.x,.42,d.z,api.status(d)==='告警'?'alarm':d.offline?'offline':'normal',()=>onDevice(d.id),d.mobile,d.id!==selected));
    }else{
      sites.forEach(b=>{const warn=api.devices.some(d=>d.site===b.id&&api.status(d)==='告警');
        addMarker(b.id,b.name,b.x,b.h+2.7,b.z,warn?'alarm':'normal',()=>onSite(b.id));
      });
    }
    positionCamera();
  }
  function drawFallback(){
    ctx.clearRect(0,0,width,height);
    const ordered=items.map(v=>({v,depth:(v.x*Math.sin(angle)+v.z*Math.cos(angle))*.85+v.y*.55})).sort((a,b)=>a.depth-b.depth);
    function face(coords,c,light){ctx.beginPath();coords.forEach(([x,y,z],i)=>{const p=projection(x,y,z);if(i)ctx.lineTo(...p);else ctx.moveTo(...p);});ctx.closePath();
      const n=parseInt(c.slice(1),16),rgb=[n>>16,n>>8&255,n&255].map(k=>Math.min(255,Math.round(k*light)));ctx.fillStyle='rgb('+rgb.join(',')+')';ctx.fill();}
    for(const {v} of ordered){const x=v.x,z=v.z,a=v.w/2,b=v.d/2,top=v.y+v.h/2,low=v.y-v.h/2;
      const sx=Math.sign(Math.sin(angle))||1,sz=Math.sign(Math.cos(angle))||1;
      face([[x+sx*a,top,z-b],[x+sx*a,top,z+b],[x+sx*a,low,z+b],[x+sx*a,low,z-b]],v.color,.69);
      face([[x-a,top,z+sz*b],[x+a,top,z+sz*b],[x+a,low,z+sz*b],[x-a,low,z+sz*b]],v.color,.85);
      face([[x-a,top,z-b],[x+a,top,z-b],[x+a,top,z+b],[x-a,top,z+b]],v.color,1.08);
    }
  }
  function signalField(ms){
    sig.clearRect(0,0,width,height);if(site)return;
    const pos=(x,y,z)=>projection(x,y,z);
    function stroke(points,color,size){
      sig.strokeStyle=color;sig.lineWidth=size;sig.beginPath();
      points.forEach((p,i)=>i?sig.lineTo(...p):sig.moveTo(...p));sig.stroke();
    }
    if(links){
      const routes=[[[-36,.47,.8],[24,.47,.8],[24,.47,-4.2]],[[46,.47,26],[46,.47,.8],[4,.47,.8],[4,.47,8]]];
      for(const [index,path] of routes.entries()){
        const ps=path.map(p=>pos(...p));stroke(ps,'#62dddd30',4);stroke(ps,'#81e7e49c',1.12);
        const lengths=ps.slice(1).map((p,i)=>Math.hypot(p[0]-ps[i][0],p[1]-ps[i][1])),total=lengths.reduce((a,b)=>a+b,0);
        let walk=((ms/6500+index*.34)%1)*total;
        for(let i=0;i<lengths.length;i++){if(walk>lengths[i]){walk-=lengths[i];continue;}
          const t=walk/lengths[i],start=ps[i],end=ps[i+1];
          const x=start[0]+(end[0]-start[0])*t,y=start[1]+(end[1]-start[1])*t;
          const g=sig.createRadialGradient(x,y,0,x,y,7);g.addColorStop(0,'#9bfff0ea');g.addColorStop(1,'#7effe700');sig.fillStyle=g;sig.fillRect(x-7,y-7,14,14);break;}
      }
    }
    const a=api.incidents.find(i=>i.state!=='已关闭');if(!a)return;
    const d=api.devices.find(i=>i.id===a.device),b=sites.find(i=>i.id===d.site);
    const x=b.x+b.w*.21,z=b.z+b.d*.12,y=b.h+1.2;
    const corners=[[-1,-1],[1,-1],[1,1],[-1,1],[-1,-1]].map(([i,j])=>pos(b.x+i*b.w*.51,b.h+1,b.z+j*b.d*.51));
    stroke(corners,'#ffd38a83',1.1);
    const center=pos(x,y,z),tip=pos(x,y+8,z);const glow=sig.createLinearGradient(...tip,...center);
    glow.addColorStop(0,'#ffc06600');glow.addColorStop(1,'#ffb44a64');
    sig.fillStyle=glow;sig.beginPath();sig.moveTo(tip[0]-4,tip[1]);sig.lineTo(tip[0]+4,tip[1]);sig.lineTo(center[0]+8,center[1]);sig.lineTo(center[0]-8,center[1]);sig.closePath();sig.fill();
    for(let k=0;k<2;k++){
      const phase=(ms/2800+k*.5)%1,r=1+phase*3.3;
      const points=Array.from({length:37},(_,j)=>pos(x+Math.cos(j*Math.PI/18)*r,y,z+Math.sin(j*Math.PI/18)*r));
      stroke(points,'rgba(255,190,99,'+(1-phase)*.87+')',1.3);
    }
  }
  function loop(ms){
    frame=requestAnimationFrame(loop);
    if(!active||lost||document.hidden||ms-last<(reduced?180:70))return;
    last=ms;
    const moving=labels.some(l=>l.moving);if(!dirty&&!moving&&(site||reduced))return;
    signalField(reduced?550:ms);
    const now=Date.now();const end=trackSeconds==null?now:api.started+trackSeconds*1000;
    if(!renderer&&dirty)drawFallback();
    for(const l of labels){
      if(l.moving){const p=api.position(api.devices.find(d=>d.id===l.id),end);l.x=p.x;l.z=p.z;}
      l.group.position.set(l.x,l.y+.02,l.z);
      const [x,y]=projection(l.x,l.y+(site?1:0),l.z);
      l.anchor.style.left=x+'px';l.anchor.style.top=y+'px';
      if(l.id===selected)l.anchor.classList.add('selected');
    }
    if(renderer&&(dirty||moving))renderer.render(world,camera);
    dirty=false;
  }
  host.addEventListener('pointerdown',e=>{if(e.target!==canvas || e.button!==0)return;drag={x:e.clientX,y:e.clientY,angle,moved:false};canvas.setPointerCapture(e.pointerId);});
  host.addEventListener('pointermove',e=>{if(!drag)return;const dx=e.clientX-drag.x;if(Math.abs(dx)>4)drag.moved=true;if(drag.moved){angle=drag.angle-dx*.009;positionCamera();}});
  host.addEventListener('pointerup',e=>{
    if(!drag)return;const click=!drag.moved&&Math.abs(e.clientY-drag.y)<6;drag=null;
    if(click&&!site){
      const rect=host.getBoundingClientRect();const point=new T.Vector2((e.clientX-rect.left)/width*2-1,-(e.clientY-rect.top)/height*2+1);
      const ray=new T.Raycaster();ray.setFromCamera(point,camera);let nearest=Infinity,hit;
      sites.forEach(b=>{const p=ray.ray.intersectBox(new T.Box3(new T.Vector3(b.x-b.w/2,0,b.z-b.d/2),new T.Vector3(b.x+b.w/2,b.h+2,b.z+b.d/2)),new T.Vector3());if(p){const dist=p.distanceTo(camera.position);if(dist<nearest){hit=b;nearest=dist;}}});
      if(hit)onSite(hit.id);
    }
  });
  host.addEventListener('pointercancel',()=>{drag=null;});host.addEventListener('keydown',e=>{if(e.target!==host)return;
    if(e.key==='ArrowLeft'||e.key==='ArrowRight'){e.preventDefault();angle+=(e.key==='ArrowLeft'?-.26:.26);positionCamera();}});
  canvas.addEventListener('webglcontextlost',e=>{e.preventDefault();lost=true;});
  canvas.addEventListener('webglcontextrestored',()=>{lost=false;meshBuild();dirty=true;});
  new ResizeObserver(resize).observe(host);resize();rebuild();frame=requestAnimationFrame(loop);
  return {
    setSite(id,level=1,selectedId=''){site=sites.find(b=>b.id===id)??null;floor=level;selected=selectedId;angle=.59;zoom=1;trackSeconds=null;rebuild();},
    track(id,seconds){trackSeconds=seconds;selected=id;clearTrail();const d=api.devices.find(d=>d.id===id);
      if(d?.mobile&&seconds!=null){const end=api.started+seconds*1000;const points=Array.from({length:65},(_,i)=>{const p=api.position(d,end-(64-i)*1000);return new T.Vector3(p.x,.43,p.z);});
        if(renderer){trail=new T.Line(new T.BufferGeometry().setFromPoints(points),trailMaterial);world.add(trail);}
        else{drawFallback();ctx.beginPath();points.forEach((p,i)=>{const a=projection(p.x,p.y,p.z);if(i)ctx.lineTo(...a);else ctx.moveTo(...a);});ctx.lineWidth=2;ctx.strokeStyle='#79e5cf';ctx.stroke();}
      }dirty=!!renderer;},
    toggleLinks(){links=!links;dirty=true;return links;},
    rotate(){angle+=Math.PI/6;positionCamera();},zoom(){zoom=zoom===1?1.24:1;positionCamera();},reset(){angle=.59;zoom=1;positionCamera();},
    refresh(){rebuild();},visible(on){active=on;dirty=true;if(on)resize();},
    stop(){cancelAnimationFrame(frame);}
  };
}
