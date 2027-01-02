// Records how the web playground's pebble.js moves: node record-trace.js playground.js > playground-trace.json
const fs = require('fs'); eval(fs.readFileSync(process.argv[2], 'utf8') + ';globalThis.Pebble=Pebble');
Math.random = () => .5;
const runs = {
  walk: [[1], [1, (p,t) => p.move(560+t*450, 330)], [1.5]],
  back: [[.3], [.7, (p,t) => p.move(560-t*600, 330+t*200)], [2]],
  dash: [[.3], [.35, (p,t) => p.move(560+t*9000, 330)], [2.5]],
  click: [[1], [0, p => p.press(560,330)], [.1], [0, p => p.release()], [1]],
  scroll: [[.2], [.3, p => p.wheel(12)], [1.5]],
  drag: [[.2], [0, p => p.press(560,330)], [.8, (p,t) => p.move(560+t*700, 330)], [.6], [0, p => p.release()], [1.5]],
  shake: [[.2], [.7, (p,t) => p.move(560+Math.sin(t*40)*90, 330)], [3.5]],
  nap: [[14], [.3, (p,t) => p.move(560+t*480, 330)], [1]],
  asking: [[.2], [0, p => p.setClaude('asking')], [2]],
  finished: [[.2], [0, p => p.setClaude('finished')], [6]],
  failed: [[.2], [0, p => p.setClaude('failed')], [1]],
  working: [[.2], [0, p => p.setClaude('working')], [3]],
};
const out = {};
for (const [name, parts] of Object.entries(runs)) {
  const p = new Pebble(); p.x = p.y = 400; p.cx = p.px = 560; p.cy = p.py = 330; p.turnX = 560; p.size = 100;
  const rows = []; let n = 0;
  for (const [secs, f] of parts) {
    if (!secs) { f(p); continue; }
    for (let i = 0; i < Math.round(secs*120); i++) { if (f) f(p, i/120); p.step(1/120); if (++n % 12 === 0) rows.push([p.state, p.claude, ...[p.x,p.y,p.face,p.rot,p.phase,p.walk,p.sq,p.z,p.tuck,p.sit,p.nap,p.lid,p.gx,p.gy,p.pupil,...p.ant.map(a => a.a)].map(v => +v.toFixed(5))]); }
  }
  out[name] = rows;
}
console.log(JSON.stringify(out).replace(/\],\[/g, '],\n['));
