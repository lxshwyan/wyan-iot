import test from 'node:test';import assert from 'node:assert/strict';import {createMock} from './mock.mjs';
test('incident lifecycle changes counts and preserves historical telemetry',()=>{
 const api=createMock(10000000),ac=api.devices.find(d=>d.id==='AC-07'),item=api.forDevice(ac.id);
 assert.equal(api.devices.length,48);assert.equal(api.counts().online,46);assert.equal(api.update(item.id,'close','检查'),false);
 assert.equal(api.update(item.id,'ack','',10000100),true);assert.equal(api.update(item.id,'ack'),false);
 assert.equal(api.update(item.id,'close',' ',10000200),false);assert.equal(api.update(item.id,'close','已复测',10000300),true);
 assert.equal(api.status(ac),'正常');assert.equal(api.counts().active,2);assert.ok(api.value(ac,10000200)>ac.limit);assert.ok(api.value(ac,10000500)<ac.limit);
 assert.equal(api.value(api.devices.find(d=>d.offline)),null);assert.equal(createMock(10000000).counts().active,3);
});
