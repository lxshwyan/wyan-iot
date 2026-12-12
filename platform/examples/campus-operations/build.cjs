const fs = require('node:fs');
const path = require('node:path');
const build = require('esbuild');
const threeDir = path.resolve(path.dirname(require.resolve('three')), '..');
const script = build.buildSync({
  entryPoints: [path.join(__dirname,'src/app.js')], bundle:true, minify:true, write:false,
  target:'es2020', format:'iife', nodePaths:[path.dirname(threeDir)], legalComments:'inline',
}).outputFiles[0].text;
const read = f => fs.readFileSync(path.join(__dirname,f),'utf8');
const html = read('shell.html').replace('/*INLINE_STYLE*/',()=>read('src/style.css'))
  .replace('/*INLINE_SCRIPT*/',()=>script.replace(/<\/script/gi,'<\\/script'))
  .replace('THIRD_PARTY_LICENSE',()=>fs.readFileSync(path.join(threeDir,'LICENSE'),'utf8'));
fs.writeFileSync(path.join(__dirname,'index.html'),html);
