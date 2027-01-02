namespace PebbleCursor.Core;

public enum Doing { Idle, Follow, Dash, Scroll, Drag, Dizzy, Sit, Sleep }
public enum Mood { Idle, Working, Asking, Finished, Failed }

/// <summary>Pebble's behaviour: the mouse goes in, a pose comes out. No Windows here, so it can be tested anywhere.
/// The numbers are the ones tuned in the web playground (pebble.js); PetTests checks that both move alike.
/// Positions are screen pixels. <see cref="Unit"/> is the screen's scale (1.5 at 150 %).</summary>
public sealed class Pet
{
    // ---- settings ----
    public double Size = 96, Pace = 1, Gap = 1, Unit = 1;
    public double SitAfter = 6, SleepAfter = 12;
    public bool Calm;
    public Func<double> Random = System.Random.Shared.NextDouble;

    // ---- pose, read by the painter ----
    public Doing State { get; private set; }
    public Mood Mood { get; private set; }
    public double X = 300, Y = 300, Face = 1, Rot, Phase, Walk, Squash, Z, Tuck, Sit, Nap, Lid, GazeX, GazeY, Pupil = 1, T;
    public readonly double[] AntennaAngle = new double[4];
    readonly double[] antennaV = new double[4];

    public double Vx, Vy, Cx = 400, Cy = 260;
    double cvx, cvy, px = 400, py = 260, still, moodT, faceTo = 1, rotV, squashV, zV, blink, nextBlink = 2;
    double downX, downY, scrollT, scrollV, dizzyT, turnX, hopIn, restX = 400, restY = 260;
    int lastDir;
    bool down, dragging, moving;
    readonly List<double> turns = [];

    const double Tau = Math.PI * 2;
    static double Ease(double k, double dt) => 1 - Math.Exp(-k * dt);
    static void To(ref double v, double goal, double k, double dt) => v += (goal - v) * Ease(k, dt);
    double S => Size * Unit;

    public void Place(double x, double y, double cx, double cy) { X = x; Y = y; Cx = px = turnX = restX = cx; Cy = py = restY = cy; }

    // ---------- what the mouse does ----------
    public void Move(double x, double y)
    {
        // Measured from where the pointer rested, so slow movement counts but a trembling desk doesn't wake it.
        if (Hypot(x - restX, y - restY) > (State == Doing.Sleep ? 3 : 1) * Unit)
        {
            if (State == Doing.Sleep) Hop(1);
            still = 0; restX = x; restY = y;
        }
        var dir = Math.Sign(x - Cx);
        if (dir != 0 && dir != lastDir)
        {
            if (Math.Abs(Cx - turnX) > 45 * Unit) turns.Add(T); else turns.Clear();
            turnX = Cx; lastDir = dir;
        }
        Cx = x; Cy = y;
        if (down && !dragging && Hypot(x - downX, y - downY) > 6 * Unit) dragging = true;
        turns.RemoveAll(t => T - t >= 1.1);
        if (turns.Count >= 5 && !dragging && dizzyT == 0) { dizzyT = 3; turns.Clear(); }
    }

    public void Press(double x, double y)
    {
        Move(x, y);
        down = true; downX = x; downY = y; still = 0; squashV += 9; blink = .22; antennaV[3] += 14; antennaV[2] += 9;
    }

    public void Release()
    {
        if (!down) return;
        if (dragging) Hop(.7);
        down = dragging = false; still = 0;
    }

    /// <summary>Wheel movement as a browser reports it: about 100 a notch, positive when the page goes down.</summary>
    public void Wheel(double d) { scrollT = .45; scrollV = Math.Clamp(scrollV + d * .035, -14, 14); still = 0; }

    public void SetMood(Mood m) { if (m == Mood) return; Mood = m; moodT = 0; hopIn = 0; still = 0; }

    void Hop(double k) { if (!Calm && Z == 0) zV = 900 * k; }
    static double Hypot(double a, double b) => Math.Sqrt(a * a + b * b);

    /// <summary>Moves time on in small equal steps, so it behaves the same on 60 Hz and 144 Hz screens.</summary>
    public void Advance(double dt)
    {
        for (var left = dt; left > 1e-4; left -= 1 / 120.0) Step(Math.Min(left, 1 / 120.0));
    }

    // ---------- decide and move ----------
    public void Step(double dt)
    {
        T += dt; still += dt; moodT += dt;
        double s = S, u = s / 1024;
        To(ref cvx, (Cx - px) / dt, 18, dt); To(ref cvy, (Cy - py) / dt, 18, dt);
        px = Cx; py = Cy;
        dizzyT = Math.Max(0, dizzyT - dt); scrollT = Math.Max(0, scrollT - dt);
        if (Mood == Mood.Finished && moodT > 5) SetMood(Mood.Idle);
        var awake = Mood is Mood.Asking or Mood.Finished or Mood.Failed;

        if (dragging) Hang(s, u, dt);
        else if (dizzyT > 0) { State = Doing.Dizzy; Vx *= 1 - Ease(6, dt); Vy *= 1 - Ease(6, dt); moving = false; }
        else Follow(s, awake, dt);
        if (!dragging) { X += Vx * dt; Y += Vy * dt; To(ref Face, faceTo, 14, dt); }
        var speed = Hypot(Vx, Vy);
        Turn(speed, u, dt);

        To(ref Tuck, State is Doing.Dash or Doing.Scroll ? 1 : 0, 16, dt);
        To(ref Sit, State == Doing.Sit || (State == Doing.Dizzy && dizzyT < 2.3) ? 1 : 0, 9, dt);
        To(ref Nap, State == Doing.Sleep ? 1 : 0, 5, dt);
        To(ref Walk, State == Doing.Follow ? Math.Clamp(speed / (s * 2), .35, 1) : 0, 14, dt);
        Phase += Math.Min(speed / (s * .115), 26) * dt;

        if (awake && State != Doing.Drag)
        {
            hopIn -= dt;
            var done = Mood == Mood.Finished;
            if ((done ? moodT < 1.8 : Mood == Mood.Asking) && hopIn <= 0) { Hop(done ? 1.15 : .75); hopIn = done ? .55 : 1.5; }
        }
        if (zV != 0 || Z > 0)
        {
            zV -= 5200 * dt; Z += zV * dt;
            if (Z <= 0) { Z = 0; squashV += Math.Clamp(-zV / 110, 0, 8); zV = 0; }
        }
        squashV += (-420 * Squash - 17 * squashV) * dt; Squash = Math.Clamp(Squash + squashV * dt, -.3, .4);

        nextBlink -= dt;
        if (nextBlink < 0) { blink = .16; nextBlink = 1.8 + Random() * 3.6; }
        blink = Math.Max(0, blink - dt);
        To(ref Lid, State == Doing.Sleep ? 1.06 : blink > 0 ? 1 : State == Doing.Dizzy ? .25 : Mood == Mood.Failed ? .34 : State == Doing.Sit ? .2 : 0,
            State == Doing.Sleep ? 5 : 34, dt);
        To(ref Pupil, Mood == Mood.Asking ? 1.32 : Mood == Mood.Failed ? .55 : State == Doing.Drag ? 1.18 : State == Doing.Dizzy ? .7 : 1, 10, dt);
        Look(s, u, dt);
        Feel(s, dt);
    }

    /// <summary>Hooked on the pointer by the tallest antenna, swinging like a weight on a string.</summary>
    void Hang(double s, double u, double dt)
    {
        State = Doing.Drag; moving = false;
        To(ref Face, faceTo, 14, dt);
        double len = 445 * u, ox = 27 * u * Face, pull = Math.Clamp(cvx / (s * 9), -1.1, 1.1);
        rotV += (-60 * Math.Sin(Rot - pull) - 5 * rotV) * dt; Rot += rotV * dt;
        double sin = Math.Sin(Rot), cos = Math.Cos(Rot);
        Vx = cvx; Vy = cvy;
        To(ref X, Cx - sin * len - ox * cos, 28, dt); To(ref Y, Cy + cos * len - ox * sin, 28, dt);
    }

    void Follow(double s, bool awake, double dt)
    {
        double dx = X - Cx, dy = Y - Cy, d = Hypot(dx, dy); if (d == 0) d = 1;
        var near = s * .78 * Gap + 14 * Unit;
        if (d > near * 1.3 || d < near * .72) moving = true;
        double tx = 0, ty = 0;
        if (moving)
        {
            // Stop beside the pointer, preferring its lower side so it hides less of what you read.
            double ux = dx / d, uy = dy / d + .12, n = Hypot(ux, uy); if (n == 0) n = 1;
            double ex = Cx + ux / n * near - X, ey = Cy + uy / n * near - Y, e = Hypot(ex, ey);
            var v = Math.Min(s * 22 * Pace, e * 7 * Pace);
            if (e < 3 * Unit) moving = false; else { tx = ex / e * v; ty = ey / e * v; }
        }
        var k = moving ? 11 : 14;
        To(ref Vx, tx, k, dt); To(ref Vy, ty, k, dt);
        var sp = Hypot(Vx, Vy);
        State = scrollT > 0 ? Doing.Scroll
            : !Calm && (sp > s * 9 || (State == Doing.Dash && sp > s * 4.5)) ? Doing.Dash
            : sp > 14 * Unit ? Doing.Follow
            : !awake && still > SleepAfter ? Doing.Sleep
            : !awake && still > SitAfter ? Doing.Sit : Doing.Idle;
        if (Math.Abs(Vx) > 25 * Unit) faceTo = Math.Sign(Vx);
    }

    /// <summary>Rolls like the stone it is, then settles upright the short way round.</summary>
    void Turn(double speed, double u, double dt)
    {
        if (State == Doing.Dash) { rotV = Math.Clamp(speed / (Rig.Radius * u) * (Vx < 0 ? -1 : 1), -26, 26); Rot += rotV * dt; }
        else if (State == Doing.Scroll && !Calm) { scrollV *= 1 - Ease(3, dt); Rot += scrollV * dt; rotV = scrollV; }
        else if (State != Doing.Drag)
        {
            scrollV = 0;
            var goal = Math.Floor(Rot / Tau + .5) * Tau;
            if (State == Doing.Dizzy) goal += Math.Sin(T * 7) * .22 * Math.Min(1, dizzyT);
            rotV += (90 * (goal - Rot) - 13 * rotV) * dt; Rot += rotV * dt;
        }
    }

    /// <summary>The eye stays on the pointer, whatever way the body is turned.</summary>
    void Look(double s, double u, double dt)
    {
        double lx = Cx - X, ly = Cy - (Y - Z * u), d = Hypot(lx, ly); if (d == 0) d = 1;
        var far = Math.Min(1, d / (s * .7));
        lx = lx / d * far; ly = ly / d * far;
        if (State == Doing.Dizzy) { lx = Math.Cos(T * 13) * .8; ly = Math.Sin(T * 13) * .8; }
        else if (Mood == Mood.Working && still > .8) { lx = Math.Sin(T * 2.6) > 0 ? .85 : -.85; ly = .15; }
        double c = Math.Cos(-Rot), n = Math.Sin(-Rot);
        To(ref GazeX, (lx * c - ly * n) * Side * 105, 16, dt); To(ref GazeY, (lx * n + ly * c) * 92, 16, dt);
    }

    int Side => Face < 0 ? -1 : 1;

    void Feel(double s, double dt)
    {
        for (var i = 0; i < 4; i++)
        {
            var a = Rig.Antennae[i];
            var g = Calm ? 0 : Math.Sin(T * 1.7 + i * 1.3) * .05;
            if (State != Doing.Drag) g += Math.Clamp(-Vx * Side / (s * 9), -.8, .8) * (.6 + .15 * i);
            if (Mood == Mood.Asking) g += a.Up + Math.Sin(T * 22 + i) * .05;
            if (Mood == Mood.Finished) g += Math.Sin(T * 12 + i * .9) * .22;
            if (Mood == Mood.Failed || State == Doing.Sleep) g += a.Droop;
            if (State == Doing.Dizzy) g += Math.Sin(T * 9 + i * 1.6) * .3;
            if (State == Doing.Drag && i == 3) g = 0;
            g -= zV / 9000;
            antennaV[i] += (170 * (g - AntennaAngle[i]) - 11 * antennaV[i]) * dt; AntennaAngle[i] += antennaV[i] * dt;
        }
    }
}
