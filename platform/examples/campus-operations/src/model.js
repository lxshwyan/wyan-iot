import {sites} from './mock.mjs';

// A static mesh list also supplies the orthographic software renderer.
export function campus() {
  const items=[];
  const add=(type,x,y,z,w,h,d,color,angle=0)=>items.push({type,x,y,z,w,h,d,color,angle});
  const box=(x,y,z,w,h,d,c,angle=0)=>add('box',x,y,z,w,h,d,c,angle);
  const cyl=(x,y,z,r,h,c)=>add('cylinder',x,y,z,r*2,h,r*2,c);
  const tree=(x,z,n)=>{
    const h=2.3+.35*(n%3);cyl(x,1,z,.18,1.8,'#586555');
    add('tree',x,h,z,h*1.05,h*1.4,h,['#3b837a','#47958a','#57998b'][n%3],n*.48);
  };
  const edge='#91b5c1',asphalt='#425563',road='#273b4b',trim='#d5dfdc',metal='#bacbd0',glass='#315770',solar='#3a5b78';
  box(0,-1.2,0,106,2.3,69,'#233c4e');box(0,-.22,0,106.6,.42,69.6,'#55929b');
  box(0,.03,0,106.1,.4,69.1,asphalt);
  // Roads, crosswalks and safety islands.
  box(0,.26,0,103,.09,6.8,road);box(13,.27,0,5.6,.1,65,road);
  box(-45,.27,0,4.2,.1,64,road);box(46,.27,0,4.2,.1,64,road);
  for(let x=-49;x<51;x+=5)box(x,.34,0,2.1,.07,.14,trim);
  for(let z=-29;z<31;z+=4)box(13,.34,z,.12,.07,1.8,trim);
  for(const x of [-7,41])for(let j=-3;j<=3;j++)box(x,.35,j*.72,2,.07,.32,'#d6ded7');
  for(let x=-48;x<50;x+=10){box(x,.32,32.4,7,.17,.4,edge);box(x,.32,-32.4,7,.17,.4,edge);}
  for(let k=0;k<15;k++){tree(-47+k*6.8,-30.4,k);if(k<11)tree(-46+k*6.8,30.6,k+1);}
  for(let k=0;k<6;k++){tree(-50,-22+k*8.5,k+2);tree(50,-23+k*8.4,k+1);}
  function insetPad(b){box(b.x,.43,b.z,b.w+2.3,.4,b.d+2,edge);}
  function windows(b,levels,spacing){
    for(let level=0;level<levels;level++){
      const y=1.9+(b.h-1.3)/levels*(level+.25);
      for(let x=-b.w/2+1.3;x<b.w/2-1;x+=spacing){
        box(b.x+x,y,b.z+b.d/2+.045,spacing*.64,.95,.14,glass);
        box(b.x+x,y,b.z-b.d/2-.045,spacing*.64,.95,.14,glass);
      }
      for(let z=-b.d/2+1.5;z<b.d/2-1;z+=spacing)
        box(b.x+b.w/2+.04,y,b.z+z,.14,.95,spacing*.62,glass);
    }
  }
  function fan(x,y,z){
    box(x,y+.34,z,2.9,.7,2.5,'#7b9199');cyl(x,y+.77,z,.84,.16,'#415867');
    for(let i=0;i<3;i++)box(x,y+.88,z,1.45,.08,.15,'#adc2c6',i*Math.PI/3);
  }
  function roofRim(b){
    box(b.x,b.h+.67,b.z,b.w+.65,.38,b.d+.65,trim);
    for(const sign of [-1,1]){
      box(b.x,b.h+.98,b.z+sign*b.d/2,b.w+.5,.49,.18,edge);
      box(b.x+sign*b.w/2,b.h+.98,b.z,.18,.49,b.d,edge);
    }
  }
  for(const b of sites){
    insetPad(b);
    box(b.x,b.h/2+.57,b.z,b.w,b.h,b.d,b.id==='B1'?glass:metal);roofRim(b);
    if(b.id==='A1'){
      for(let i=0;i<6;i++){
        const x=b.x-b.w/2+3.1+i*6.1;
        add('gable',x,b.h+1.55,b.z,5.9,1.65,b.d-.5,'#c0d2d3');
        box(x-.65,b.h+2.09,b.z,1.28,.14,b.d*.79,'#658e9f');
        for(let j=-3;j<=3;j++)box(x,b.h+2.43,b.z+j*2,.16,.1,.78,trim);
      }
      windows(b,1,3.1);
      for(let n=0;n<5;n++){const x=b.x-13+n*6.95;
        box(x,2.5,b.z+b.d/2+.14,3.4,3.6,.28,'#536e7b');
        box(x,4.55,b.z+b.d/2+.73,4.2,.32,1.52,'#e2ae61');
        for(let j=0;j<4;j++)box(x,1.3+j*.68,b.z+b.d/2+.33,3.15,.08,.08,'#99adb5');
      }
    }else if(b.id==='A2'){
      windows(b,1,3);
      for(let i=0;i<3;i++){fan(b.x-6+i*4.1,b.h+.88,b.z+2);box(b.x-5+i*4,b.h+1.21,b.z-3,2.8,.85,3.2,'#89a2aa');}
      for(let i=0;i<2;i++){
        const x=42+i*3;const z=-15+i*6;
        cyl(x,3.14,z,1.8,5.7,'#cddbd6');cyl(x,5.86,z,1.89,.33,'#dcb47c');
        cyl(x,6.03,z,1.4,.16,trim);cyl(x,5.15,z,1.85,.15,'#788e96');
      }
      for(let i=0;i<2;i++){const x=b.x-8+i*3.5;
        cyl(x,6.7,b.z-5,.8,12.6,'#a9bac3');cyl(x,12.45,b.z-5,.85,1,'#d8a06e');cyl(x,13.02,b.z-5,.64,.14,'#3c5561');}
    }else if(b.id==='B1'){
      for(let i=0;i<4;i++)box(b.x,1+i*2.8,b.z,b.w+.56,.43,b.d+.54,trim);
      for(let i=-b.w/2+.9;i<b.w/2;i+=2.2)box(b.x+i,6,b.z+b.d/2+.1,.17,b.h-.75,.18,'#a9c1c8');
      for(let k=0;k<3;k++)for(let i=0;i<5;i++){const x=b.x-b.w/2+2.05+i*3.55;
        if((i+2*k)%4===0)box(x,2.2+k*2.8,b.z+b.d/2+.13,1.25,1.35,.08,'#e9c895');}
      for(let i=-b.d/2+.9;i<b.d/2;i+=2.1)box(b.x+b.w/2+.1,6,b.z+i,.18,b.h-.75,.17,'#a9c1c8');
      box(b.x-2,b.h+1.75,b.z-1,11,2.1,6,'#a6bbc0');fan(b.x-4,b.h+2.81,b.z-1);
      cyl(b.x+5,b.h+3.8,b.z-3,.11,5.9,trim);box(b.x,3,b.z+b.d/2+1.8,9,.45,3.7,edge);
    }else{
      windows(b,1,3.2);
      for(let row=0;row<3;row++)for(let col=0;col<8;col++){
        const x=b.x-11.3+col*3.2,z=b.z-3.7+row*3.55;
        box(x,b.h+1.12,z,2.93,.27,2.55,solar);
        box(x,b.h+1.28,z,.08,.035,2.55,'#96aeb9');box(x,b.h+1.28,z,2.93,.035,.055,'#91aab5');
      }
      for(let i=0;i<4;i++)box(b.x-10+i*6.4,2.45,b.z+b.d/2+.1,3.4,3.4,.2,'#637a85');
    }
  }
  // Delivery yard, gantry, cars, lighting and utility pipework.
  for(let r=0;r<2;r++)for(let j=0;j<3;j++){
    const x=29+j*4.8,z=16+r*6.4;
    box(x,1.55,z,3,2.45,5.4,['#c29061','#5a8998','#899daf'][(r+j)%3]);
    for(let k=0;k<5;k++)box(x-1.44+k*.71,2.82,z,.08,.08,5.2,'#a7b6b5');
  }
  for(const x of [27,42]){box(x,3.45,14,.6,6.5,.65,'#e5b168');box(x,3.45,23,.6,6.5,.65,'#e5b168');box(x,6.6,18.5,.9,.8,10,'#e4b26f');}
  box(34.5,6.85,17,16,.75,.65,'#edb36a');box(34.5,6.85,20,16,.75,.65,'#edb36a');
  for(let i=0;i<6;i++){
    const x=-39+i*3.9;box(x,.34,-26.2,.11,.07,4.1,trim);
    box(x+1.5,.93,-26,1.35,.75,3.1,i%3===0?'#d0a76e':'#b2c2c5');box(x+1.5,1.49,-26.2,1.12,.45,1.45,glass);
  }
  for(const [x,z] of [[-39,-3],[3,-3],[43,4],[-20,3],[16,26]]){
    cyl(x,2.7,z,.11,4.8,trim);box(x+.62,5.15,z,1.5,.17,.32,'#d9e0cc');
  }
  for(let j=0;j<3;j++){box(22,1.5+j*.36,-25,28,.24,.25,'#c2ccbc');}
  box(48,.75,28,5.6,1.1,3.2,'#a0b4bf');box(48,2.25,28,4.4,1.9,2.4,glass);box(48,3.3,28,5.4,.36,3.1,trim);
  return items;
}

export function interior(site,level){
  const items=[];const {w,d}=site;
  const box=(x,y,z,width,h,depth,color)=>items.push({type:'box',x,y,z,w:width,h,d:depth,color,angle:0});
  box(0,-.18,0,w+.8,.56,d+.8,'#527d91');box(0,.14,0,w,.25,d,'#637c86');
  const wall='#bacbcb',glass='#70a6b7';
  for(const s of [-1,1]){box(0,s===1?.65:1.15,s*d/2,w,s===1?1:2,.25,wall);box(s*w/2,.95,0,.24,1.6,d,wall);}
  for(let j=0;j<3;j++){
    const x=(j-1)*w*.31;
    box(x,1.1,-d*.31,w*.28,1.7,.22,glass);
    box(x-w*.14,1,-d*.35,.2,1.65,d*.27,wall);
    for(let i=0;i<2;i++){
      const y=1.06,px=x+(i-.5)*w*.115;
      box(px,.68,-d*.32,w*.09,.86,d*.18,'#b4c7ca');
      box(px,y+.23,-d*.34,w*.07,.35,d*.12,level===2?'#c79961':'#668998');
      box(px,1.49,-d*.35,w*.05,.14,d*.06,'#9bb7c0');
    }
  }
  for(let i=0;i<4;i++){const x=(i-1.5)*w*.21;box(x,.65,d*.25,w*.125,.7,d*.18,'#72939d');box(x,.99,d*.25,w*.14,.16,d*.2,wall);}
  for(let i=-4;i<=4;i++)box(i*w/10,.3,0,w*.044,.05,.065,'#eed094');
  return items;
}
