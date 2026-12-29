// Pebble's mind and body. No page code here: step(dt) decides, draw(ctx) paints.
// Drawing units are the original 1024 px artwork; `size` is how tall that artwork is on screen.
const PARTS = {a1:[52,326,248,444],a2:[212,148,350,308],a3:[386,110,464,262],a4:[540,84,616,258],shinL:[304,812,394,912],footL:[196,878,356,944],shinR:[654,814,752,910],footR:[720,870,888,940],body:[186, 212, 904, 872],lid:[310,364,818,614],tuck:[202,768,858,942],pupil:[460,456,652,648]};
const ANTENNAE = [
  {img:'a1', base:[236,420], tip:[70,345],  up:.5,  droop:-.75},
  {img:'a2', base:[334,290], tip:[232,170], up:.4,  droop:-.95},
  {img:'a3', base:[446,246], tip:[395,125], up:.2,  droop:-.9},
  {img:'a4', base:[564,242], tip:[572,100], up:-.05, droop:.9},
];
const LEGS = [
  {shin:'shinL', foot:'footL', hip:[366,824], ankle:[330,900], out:-1},
  {shin:'shinR', foot:'footR', hip:[684,828], ankle:[738,898], out:1},
];
const C = [545,545], GROUND = 935, RADIUS = 330, EYE = [556,552];
const HOLE = [[318,585],[340,480],[400,405],[470,368],[545,360],[640,385],[710,430],[770,490],[835,522],[765,590],[655,705],[560,737],[500,737],[400,695],[345,625]];
const GLOW = {working:'90,169,255', asking:'255,170,50', finished:'60,215,130', failed:'255,85,85'};
const LABEL = {idle:'待著', follow:'跟隨', dash:'滾著追上', scroll:'跟著滾動', drag:'勾住游標', dizzy:'頭暈', sit:'坐下', sleep:'睡著'};
const clamp = (x,a,b) => Math.max(a, Math.min(b, x)), TAU = Math.PI*2;
const ease = (k,dt) => 1 - Math.exp(-k*dt);

class Pebble {
  constructor() {
    this.size = 96; this.pace = 1; this.gap = 1; this.calm = false; this.bones = false;
    this.sitAfter = 6; this.sleepAfter = 12;
    this.x = 300; this.y = 300; this.vx = 0; this.vy = 0;
    this.cx = 400; this.cy = 260; this.cvx = 0; this.cvy = 0; this.px = 400; this.py = 260;
    this.t = 0; this.still = 0; this.state = 'idle'; this.claude = 'idle'; this.claudeT = 0;
    this.face = 1; this.faceTo = 1; this.rot = 0; this.rotV = 0; this.phase = 0; this.walk = 0;
    this.sq = 0; this.sqV = 0; this.z = 0; this.zV = 0; this.tuck = 0; this.sit = 0; this.nap = 0;
    this.lid = 0; this.blink = 0; this.nextBlink = 2; this.gx = 0; this.gy = 0; this.pupil = 1;
    this.ant = ANTENNAE.map(() => ({a:0, v:0}));
    this.down = false; this.dragging = false; this.dx0 = 0; this.dy0 = 0;
    this.scrollT = 0; this.scrollV = 0; this.dizzyT = 0; this.turns = []; this.lastDir = 0; this.turnX = 0;
    this.moving = false; this.hopIn = 0;
  }
  // ---- what the mouse does ----
  move(x, y) {
    if (Math.hypot(x-this.cx, y-this.cy) > 1) {
      if (this.state === 'sleep') this.hop(1);
      this.still = 0;
    }
    const dx = x - this.cx, dir = Math.sign(dx);
    if (dir && dir !== this.lastDir) {
      if (Math.abs(this.cx - this.turnX) > 45) this.turns.push(this.t); else this.turns.length = 0;
      this.turnX = this.cx; this.lastDir = dir;
    }
    this.cx = x; this.cy = y;
    if (this.down && !this.dragging && Math.hypot(x-this.dx0, y-this.dy0) > 6) this.dragging = true;
    this.turns = this.turns.filter(t => this.t - t < 1.1);
    if (this.turns.length >= 5 && !this.dragging && !this.dizzyT) { this.dizzyT = 3; this.turns = []; }
  }
  press(x, y) { this.move(x, y); this.down = true; this.dx0 = x; this.dy0 = y; this.still = 0; this.sqV += 9; this.blink = .22; this.ant[3].v += 14; this.ant[2].v += 9; }
  release() { if (this.dragging) this.hop(.7); this.down = this.dragging = false; this.still = 0; }
  wheel(d) { this.scrollT = .45; this.scrollV = clamp(this.scrollV + d*.035, -14, 14); this.still = 0; }
  setClaude(s) { this.claude = s; this.claudeT = 0; this.hopIn = 0; this.still = 0; }
  hop(k) { if (!this.calm && this.z === 0) this.zV = 900*k; }

  // ---- decide and move ----
  step(dt) {
    this.t += dt; this.still += dt; this.claudeT += dt;
    const S = this.size, u = S/1024;
    this.cvx += ((this.cx-this.px)/dt - this.cvx)*ease(18,dt); this.cvy += ((this.cy-this.py)/dt - this.cvy)*ease(18,dt);
    this.px = this.cx; this.py = this.cy;
    this.dizzyT = Math.max(0, this.dizzyT-dt); this.scrollT = Math.max(0, this.scrollT-dt);
    if (this.claude === 'finished' && this.claudeT > 5) this.setClaude('idle');
    const awake = this.claude === 'asking' || this.claude === 'finished' || this.claude === 'failed';

    let spin = null;
    if (this.dragging) {
      this.state = 'drag';
      this.face += (this.faceTo-this.face)*ease(14,dt);
      const L = 445*u, ox = 27*u*this.face;
      const pull = clamp(this.cvx/ (S*9), -1.1, 1.1);
      this.rotV += (-60*Math.sin(this.rot - pull) - 5*this.rotV)*dt; this.rot += this.rotV*dt;
      const s = Math.sin(this.rot), c = Math.cos(this.rot), k = ease(28,dt);
      this.vx = this.cvx; this.vy = this.cvy; this.moving = false;
      this.x += (this.cx - s*L - ox*c - this.x)*k; this.y += (this.cy + c*L - ox*s - this.y)*k;
      spin = 'held';
    } else if (this.dizzyT) {
      this.state = 'dizzy'; this.vx *= 1-ease(6,dt); this.vy *= 1-ease(6,dt); this.moving = false;
    } else {
      let dx = this.x-this.cx, dy = this.y-this.cy, d = Math.hypot(dx,dy) || 1;
      const near = S*.78*this.gap + 14;
      if (d > near*1.3 || d < near*.72) this.moving = true;
      let tx = 0, ty = 0;
      if (this.moving) {
        // Stop beside the pointer, preferring its lower side so it hides less of what you read.
        let ux = dx/d, uy = dy/d + .12; const n = Math.hypot(ux,uy) || 1; ux /= n; uy /= n;
        const ex = this.cx+ux*near-this.x, ey = this.cy+uy*near-this.y, e = Math.hypot(ex,ey);
        const top = S*22*this.pace, v = Math.min(top, e*7*this.pace);
        if (e < 3) this.moving = false; else { tx = ex/e*v; ty = ey/e*v; }
      }
      const k = ease(this.moving ? 11 : 14, dt);
      this.vx += (tx-this.vx)*k; this.vy += (ty-this.vy)*k;
      const sp = Math.hypot(this.vx,this.vy);
      if (this.scrollT) { this.state = 'scroll'; spin = 'scroll'; }
      else if (!this.calm && (sp > S*9 || (this.state === 'dash' && sp > S*4.5))) { this.state = 'dash'; spin = 'dash'; }
      else if (sp > 14) this.state = 'follow';
      else if (!awake && this.still > this.sleepAfter) this.state = 'sleep';
      else if (!awake && this.still > this.sitAfter) this.state = 'sit';
      else this.state = 'idle';
      if (Math.abs(this.vx) > 25) this.faceTo = Math.sign(this.vx);
    }
    if (!this.dragging) { this.x += this.vx*dt; this.y += this.vy*dt; this.face += (this.faceTo-this.face)*ease(14,dt); }
    const speed = Math.hypot(this.vx,this.vy);

    // Rolling, then settling upright again the short way round.
    if (spin === 'dash') { this.rotV = speed/(RADIUS*u)*(this.vx < 0 ? -1 : 1); this.rotV = clamp(this.rotV,-26,26); this.rot += this.rotV*dt; }
    else if (spin === 'scroll' && !this.calm) { this.scrollV *= 1-ease(3,dt); this.rot += this.scrollV*dt; this.rotV = this.scrollV; }
    else if (spin !== 'held') {
      this.scrollV = 0;
      let goal = Math.round(this.rot/TAU)*TAU;
      if (this.state === 'dizzy') goal += Math.sin(this.t*7)*.22*Math.min(1,this.dizzyT);
      this.rotV += (90*(goal-this.rot) - 13*this.rotV)*dt; this.rot += this.rotV*dt;
    }

    // Body parameters ease towards what the state wants.
    const st = this.state, to = (key,v,k) => { this[key] += (v-this[key])*ease(k,dt); };
    to('tuck', (st === 'dash' || st === 'scroll') ? 1 : 0, 16);
    to('sit', st === 'sit' || (st === 'dizzy' && this.dizzyT < 2.3) ? 1 : 0, 9);
    to('nap', st === 'sleep' ? 1 : 0, 5);
    to('walk', st === 'follow' ? clamp(speed/(S*2),.35,1) : 0, 14);
    this.phase += Math.min(speed/(S*.115), 26)*dt;

    if (awake && st !== 'drag') {
      this.hopIn -= dt;
      const reps = this.claude === 'finished' ? this.claudeT < 1.8 : this.claude === 'asking';
      if (reps && this.hopIn <= 0) { this.hop(this.claude === 'finished' ? 1.15 : .75); this.hopIn = this.claude === 'finished' ? .55 : 1.5; }
    }
    if (this.zV || this.z > 0) {
      this.zV -= 5200*dt; this.z += this.zV*dt;
      if (this.z <= 0) { this.z = 0; this.sqV += clamp(-this.zV/110,0,8); this.zV = 0; }
    }
    this.sqV += (-420*this.sq - 17*this.sqV)*dt; this.sq = clamp(this.sq + this.sqV*dt, -.3, .4);

    this.nextBlink -= dt;
    if (this.nextBlink < 0) { this.blink = .16; this.nextBlink = 1.8 + Math.random()*3.6; }
    this.blink = Math.max(0, this.blink-dt);
    const lid = st === 'sleep' ? 1.06 : this.blink > 0 ? 1 : st === 'dizzy' ? .25 : this.claude === 'failed' ? .34 : st === 'sit' ? .2 : 0;
    to('lid', lid, st === 'sleep' ? 5 : 34);
    to('pupil', this.claude === 'asking' ? 1.32 : this.claude === 'failed' ? .55 : st === 'drag' ? 1.18 : st === 'dizzy' ? .7 : 1, 10);

    // Where it looks: at the pointer, whatever way the body is turned.
    let lx = this.cx-this.x, ly = this.cy-(this.y - this.z*u); const ld = Math.hypot(lx,ly)||1, far = Math.min(1, ld/(S*.7));
    lx = lx/ld*far; ly = ly/ld*far;
    if (st === 'dizzy') { lx = Math.cos(this.t*13)*.8; ly = Math.sin(this.t*13)*.8; }
    else if (this.claude === 'working' && this.still > .8) { lx = Math.sin(this.t*2.6) > 0 ? .85 : -.85; ly = .15; }
    const f = this.face < 0 ? -1 : 1, r = this.rot, c = Math.cos(-r), s = Math.sin(-r);
    const wx = lx*c - ly*s, wy = lx*s + ly*c;
    to('gx', wx*f*105, 16); to('gy', wy*92, 16);

    ANTENNAE.forEach((A,i) => {
      const n = this.ant[i]; let g = this.calm ? 0 : Math.sin(this.t*1.7+i*1.3)*.05;
      if (st !== 'drag') g += clamp(-this.vx*f/(S*9),-.8,.8)*(.6+.15*i);
      if (this.claude === 'asking') g += A.up + Math.sin(this.t*22+i)*.05;
      if (this.claude === 'finished') g += Math.sin(this.t*12+i*.9)*.22;
      if (this.claude === 'failed' || st === 'sleep') g += A.droop;
      if (st === 'dizzy') g += Math.sin(this.t*9+i*1.6)*.3;
      if (st === 'drag' && i === 3) g = 0;
      g -= this.zV/9000;
      n.v += (170*(g-n.a) - 11*n.v)*dt; n.a += n.v*dt;
    });
  }

  // ---- paint ----
  part(ctx, name) { const b = PARTS[name]; ctx.drawImage(this.img[name], b[0], b[1], b[2]-b[0], b[3]-b[1]); }
  draw(ctx) {
    const u = this.size/1024, f = Math.abs(this.face) < .12 ? .12*Math.sign(this.face||1) : this.face;
    const held = this.state === 'drag', low = this.sit*70, up = this.z, breathe = this.calm ? 0 : Math.sin(this.t*(this.nap > .5 ? 1.8 : 3))*.012*(1+this.nap);
    const bob = Math.abs(Math.sin(this.phase))*-20*this.walk;
    ctx.save(); ctx.translate(this.x, this.y); ctx.scale(u, u); ctx.translate(-C[0], -C[1]);
    // soft ground shadow, so it reads on any wallpaper
    if (!held) { const k = 1/(1+up/260); ctx.fillStyle = `rgba(0,0,0,${.2*k})`; ctx.beginPath(); ctx.ellipse(C[0], GROUND-4-this.tuck*62, 270*k+this.sit*50, 26*k, 0, 0, TAU); ctx.fill(); }
    ctx.translate(C[0], C[1]-up); ctx.scale(f, 1); ctx.translate(-C[0], -C[1]);
    const glow = GLOW[this.claude];
    if (glow) {
      const a = .5 + .14*Math.sin(this.t*4), g = ctx.createRadialGradient(C[0],C[1],230,C[0],C[1],640);
      g.addColorStop(0,`rgba(255,255,255,${a+.2})`); g.addColorStop(.32,`rgba(${glow},${a+.15})`); g.addColorStop(1,`rgba(${glow},0)`); ctx.fillStyle = g; ctx.fillRect(-120,-120,1330,1330);
    }
    // squash from the ground up
    ctx.translate(C[0], GROUND); ctx.scale(1+this.sq*.55, 1-this.sq); ctx.translate(-C[0], -GROUND);
    const turn = this.rot*(f < 0 ? -1 : 1), dy = low + bob + this.nap*22;

    const legs = 1 - Math.max(this.tuck, this.nap), joints = [];
    if (legs > .03) LEGS.forEach((L,i) => {
      const ph = this.phase + i*Math.PI, w = this.walk;
      let hx = L.hip[0], hy = L.hip[1]+dy, ax = L.ankle[0] - Math.cos(ph)*46*w + L.out*this.sit*62, ay = L.ankle[1] - Math.max(0,Math.sin(ph))*52*w;
      if (up > 0) ay += 10;
      if (held) { ay += 34; ax -= L.out*18 + Math.sin(this.rot*2)*30; }
      ax = hx+(ax-hx)*legs; ay = hy+(ay-hy)*legs;
      ctx.save();
      if (held) { ctx.translate(...C); ctx.rotate(turn); ctx.translate(-C[0],-C[1]); }
      const ox = L.ankle[0]-L.hip[0], oy = L.ankle[1]-L.hip[1], nx = ax-hx, ny = ay-hy, k = Math.hypot(nx,ny)/Math.hypot(ox,oy);
      ctx.save(); ctx.translate(hx,hy); ctx.rotate(Math.atan2(ny,nx)-Math.atan2(oy,ox)); ctx.scale(Math.max(.75,Math.min(1.15,k)),k); ctx.translate(-L.hip[0],-L.hip[1]); this.part(ctx,L.shin); ctx.restore();
      ctx.save(); ctx.translate(ax,ay); ctx.rotate(-Math.max(0,Math.sin(ph))*.35*w + (held||up>0 ? L.out*.35 : 0)); ctx.scale(legs,legs); ctx.translate(-L.ankle[0],-L.ankle[1]); this.part(ctx,L.foot); ctx.restore();
      if (this.bones) this.bone(ctx,[[hx,hy],[ax,ay],[ax+L.out*105*legs,ay+18]]);
      ctx.restore();
    });

    ctx.save(); ctx.translate(C[0], C[1]+dy); ctx.rotate(turn); ctx.scale(1-breathe, 1+breathe); ctx.translate(-C[0], -C[1]);
    ANTENNAE.forEach((A,i) => { ctx.save(); ctx.translate(...A.base); ctx.rotate(this.ant[i].a); ctx.translate(-A.base[0],-A.base[1]); this.part(ctx,A.img); ctx.restore(); });
    this.part(ctx,'body');
    ctx.save(); ctx.beginPath(); HOLE.forEach((p,i) => ctx[i?'lineTo':'moveTo'](...p)); ctx.closePath(); ctx.clip();
    ctx.save(); ctx.translate(EYE[0]+this.gx, EYE[1]+this.gy); ctx.scale(this.pupil,this.pupil); ctx.translate(-EYE[0],-EYE[1]); this.part(ctx,'pupil'); ctx.restore();
    if (this.lid > .02) {
      const k = this.lid*1.56; ctx.translate(0,366); ctx.scale(1,k); ctx.translate(0,-366);
      ctx.fillStyle = 'rgba(0,0,0,.28)'; ctx.translate(0,14/k); ctx.beginPath(); ctx.ellipse(556,366,290,246,0,0,Math.PI); ctx.fill(); ctx.translate(0,-14/k);
      this.part(ctx,'lid');
    }
    ctx.restore();
    if (this.bones) {
      this.bone(ctx,[EYE,[EYE[0]+this.gx,EYE[1]+this.gy]]);
      ANTENNAE.forEach((A,i) => { const c = Math.cos(this.ant[i].a), s = Math.sin(this.ant[i].a), x = A.tip[0]-A.base[0], y = A.tip[1]-A.base[1]; this.bone(ctx,[C,A.base,[A.base[0]+x*c-y*s, A.base[1]+x*s+y*c]]); });
      LEGS.forEach(L => this.bone(ctx,[C,L.hip]));
    }
    ctx.restore();
    if (this.nap > .03) { ctx.globalAlpha = Math.min(1,this.nap*1.4); this.part(ctx,'tuck'); ctx.globalAlpha = 1; }
    ctx.restore();
    if (this.nap > .6) for (let i = 0; i < 3; i++) {
      const p = (this.t*.4+i/3)%1; ctx.globalAlpha = Math.sin(p*Math.PI)*.75; ctx.fillStyle = this.ink || '#222'; ctx.font = `700 ${this.size*(.13+p*.1)}px system-ui,sans-serif`;
      ctx.fillText('z', this.x+this.size*(.3+p*.22), this.y-this.size*(.3+p*.45)); ctx.globalAlpha = 1;
    }
  }
  bone(ctx, pts) {
    ctx.strokeStyle = ctx.fillStyle = '#ff2f6d'; ctx.lineWidth = 9; ctx.lineCap = 'round';
    ctx.beginPath(); pts.forEach((p,i) => ctx[i?'lineTo':'moveTo'](...p)); ctx.stroke();
    pts.forEach(p => { ctx.beginPath(); ctx.arc(p[0],p[1],15,0,TAU); ctx.fill(); });
  }
  async load(dir) {
    this.img = {};
    await Promise.all(Object.keys(PARTS).map(n => new Promise((ok,no) => { const i = new Image(); i.onload = ok; i.onerror = no; i.src = `${dir}/${n}.webp`; this.img[n] = i; })));
  }
}
