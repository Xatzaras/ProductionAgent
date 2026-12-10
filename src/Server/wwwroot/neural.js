'use strict';
(function (global) {
  const reducedMotion = global.matchMedia && global.matchMedia('(prefers-reduced-motion: reduce)').matches;
  let thinking = false;
  let energy = 0.18;
  let burst = 0;
  let pulseTimer = 0;
  let lastTime = performance.now();

  function createGraph(nodeCount, maxDist) {
    const nodes = Array.from({ length: nodeCount }, () => ({
      x: Math.random(),
      y: Math.random(),
      vx: (Math.random() - 0.5) * 0.00018,
      vy: (Math.random() - 0.5) * 0.00018,
      r: 1.6 + Math.random() * 1.9,
      phase: Math.random() * Math.PI * 2,
      glow: 0
    }));
    const pulses = [];
    return { nodes, pulses, maxDist };
  }

  const sidebarGraph = createGraph(28, 0.28);
  const assistantGraph = createGraph(22, 0.24);

  function resizeCanvas(canvas) {
    if (!canvas || !canvas.parentElement) return null;
    const rect = canvas.parentElement.getBoundingClientRect();
    const w = Math.max(1, Math.floor(rect.width));
    const h = Math.max(1, Math.floor(rect.height));
    const dpr = Math.min(global.devicePixelRatio || 1, 2);
    if (canvas.width !== w * dpr || canvas.height !== h * dpr) {
      canvas.width = w * dpr;
      canvas.height = h * dpr;
    }
    const ctx = canvas.getContext('2d');
    if (ctx) ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    return { ctx, w, h };
  }

  function stepGraph(graph, dt, speedBoost, darkTheme, canvas) {
    const sized = resizeCanvas(canvas);
    if (!sized || !sized.ctx) return;
    const { ctx, w, h } = sized;
    ctx.clearRect(0, 0, w, h);

    const nodes = graph.nodes;
    const moveScale = reducedMotion ? 0 : dt * (thinking ? 2.4 : 0.85);
    for (const n of nodes) {
      n.x += n.vx * moveScale;
      n.y += n.vy * moveScale;
      if (n.x < 0.04 || n.x > 0.96) n.vx *= -1;
      if (n.y < 0.04 || n.y > 0.96) n.vy *= -1;
      n.x = Math.min(0.96, Math.max(0.04, n.x));
      n.y = Math.min(0.96, Math.max(0.04, n.y));
      n.phase += dt * 0.0022 * (thinking ? 2.2 : 1);
      n.glow *= Math.pow(0.94, dt / 16);
    }

    const edges = [];
    const maxDistPx = Math.min(w, h) * graph.maxDist * 1.45;
    for (let i = 0; i < nodes.length; i++) {
      for (let j = i + 1; j < nodes.length; j++) {
        const dx = (nodes[i].x - nodes[j].x) * w;
        const dy = (nodes[i].y - nodes[j].y) * h;
        const dist = Math.hypot(dx, dy);
        if (dist < maxDistPx) {
          edges.push([i, j, 1 - dist / maxDistPx]);
        }
      }
    }

    const edgeAlphaBase = darkTheme ? (thinking ? 0.34 : 0.16) : (thinking ? 0.22 : 0.08);
    ctx.lineWidth = thinking ? 1.2 : 0.9;
    for (const [i, j, strength] of edges) {
      const a = nodes[i], b = nodes[j];
      const alpha = edgeAlphaBase * strength;
      ctx.strokeStyle = darkTheme
        ? `rgba(143, 214, 173, ${alpha.toFixed(3)})`
        : `rgba(20, 106, 85, ${alpha.toFixed(3)})`;
      ctx.beginPath();
      ctx.moveTo(a.x * w, a.y * h);
      ctx.lineTo(b.x * w, b.y * h);
      ctx.stroke();
    }

    if (!reducedMotion && edges.length > 0 && Math.random() < (thinking ? 0.32 : 0.045) * (dt / 16)) {
      const pick = edges[Math.floor(Math.random() * edges.length)];
      const forward = Math.random() > 0.5;
      graph.pulses.push({
        from: forward ? pick[0] : pick[1],
        to: forward ? pick[1] : pick[0],
        t: 0,
        speed: (thinking ? 0.0026 : 0.0011) * (0.8 + Math.random() * 0.6)
      });
      if (graph.pulses.length > 36) graph.pulses.shift();
    }

    for (let p = graph.pulses.length - 1; p >= 0; p--) {
      const pulse = graph.pulses[p];
      pulse.t += pulse.speed * dt * speedBoost;
      if (pulse.t >= 1) {
        nodes[pulse.to].glow = 1;
        graph.pulses.splice(p, 1);
        continue;
      }
      const a = nodes[pulse.from], b = nodes[pulse.to];
      const px = (a.x + (b.x - a.x) * pulse.t) * w;
      const py = (a.y + (b.y - a.y) * pulse.t) * h;

      ctx.strokeStyle = darkTheme
        ? `rgba(183, 220, 139, ${thinking ? 0.72 : 0.38})`
        : `rgba(20, 106, 85, ${thinking ? 0.45 : 0.22})`;
      ctx.lineWidth = thinking ? 1.8 : 1.2;
      ctx.beginPath();
      const tailT = Math.max(0, pulse.t - 0.18);
      ctx.moveTo((a.x + (b.x - a.x) * tailT) * w, (a.y + (b.y - a.y) * tailT) * h);
      ctx.lineTo(px, py);
      ctx.stroke();

      ctx.fillStyle = darkTheme ? 'rgba(216, 248, 176, 0.95)' : 'rgba(20, 106, 85, 0.68)';
      ctx.beginPath();
      ctx.arc(px, py, thinking ? 2.8 : 2.1, 0, Math.PI * 2);
      ctx.fill();
    }

    for (const n of nodes) {
      const nx = n.x * w, ny = n.y * h;
      const breath = 0.5 + 0.5 * Math.sin(n.phase);
      const glow = Math.max(n.glow, thinking ? breath * 0.5 : breath * 0.15);
      if (glow > 0.12) {
        ctx.fillStyle = darkTheme
          ? `rgba(183, 220, 139, ${(glow * 0.28).toFixed(3)})`
          : `rgba(85, 166, 140, ${(glow * 0.22).toFixed(3)})`;
        ctx.beginPath();
        ctx.arc(nx, ny, n.r + 4 + glow * 3, 0, Math.PI * 2);
        ctx.fill();
      }
      const baseAlpha = darkTheme ? 0.35 + glow * 0.55 : 0.2 + glow * 0.35;
      ctx.fillStyle = darkTheme
        ? `rgba(183, 220, 139, ${baseAlpha.toFixed(3)})`
        : `rgba(20, 106, 85, ${baseAlpha.toFixed(3)})`;
      ctx.beginPath();
      ctx.arc(nx, ny, n.r + glow * 0.7, 0, Math.PI * 2);
      ctx.fill();
    }
  }

  function drawGauge(canvas, pct, now) {
    const sized = resizeCanvas(canvas);
    if (!sized || !sized.ctx) return;
    const { ctx, w, h } = sized;
    ctx.clearRect(0, 0, w, h);

    const pad = 2, barH = h - pad * 2, barW = w - pad * 2;
    ctx.fillStyle = 'rgba(255, 255, 255, 0.08)';
    ctx.beginPath();
    ctx.roundRect(pad, pad, barW, barH, 5);
    ctx.fill();

    const fillW = Math.max(8, barW * pct);
    const grad = ctx.createLinearGradient(pad, 0, pad + barW, 0);
    grad.addColorStop(0, '#3a9d78');
    grad.addColorStop(0.65, '#86cb89');
    grad.addColorStop(1, '#d2f59d');
    ctx.fillStyle = grad;
    ctx.beginPath();
    ctx.roundRect(pad, pad, fillW, barH, 5);
    ctx.fill();

    if (!reducedMotion && (thinking || burst > 0.05)) {
      const scanPos = ((now * 0.0018) % 1) * fillW;
      const scanGrad = ctx.createLinearGradient(Math.max(pad, scanPos - 26), 0, Math.min(pad + fillW, scanPos + 14), 0);
      scanGrad.addColorStop(0, 'rgba(255,255,255,0)');
      scanGrad.addColorStop(0.6, 'rgba(255,255,255,0.45)');
      scanGrad.addColorStop(1, 'rgba(255,255,255,0)');
      ctx.fillStyle = scanGrad;
      ctx.beginPath();
      ctx.roundRect(pad, pad, fillW, barH, 5);
      ctx.fill();
    }
  }

  function frame(now) {
    const dt = Math.min(64, Math.max(8, now - lastTime));
    lastTime = now;
    pulseTimer += dt;

    const target = thinking
      ? 0.84 + 0.12 * Math.sin(now * 0.0045)
      : (burst > 0.02 ? 0.96 : 0.16 + 0.05 * Math.sin(now * 0.0014));
    burst *= Math.pow(0.92, dt / 16);
    energy += (target - energy) * Math.min(1, dt * 0.006);

    const stateEl = document.getElementById('neural-state');
    if (stateEl && pulseTimer > 110) {
      pulseTimer = 0;
      const pctInt = Math.round(energy * 100);
      stateEl.textContent = thinking ? `Συνάψεις · ${pctInt}%` : (burst > 0.15 ? `Έτοιμο · ${pctInt}%` : `Αναμονή · ${pctInt}%`);
    }

    const sidebarCanvas = document.getElementById('neural-sidebar-canvas');
    const assistantCanvas = document.getElementById('neural-assistant-canvas');
    const gaugeCanvas = document.getElementById('neural-gauge-canvas');
    if (sidebarCanvas) stepGraph(sidebarGraph, dt, thinking ? 1.5 : 1, true, sidebarCanvas);
    if (assistantCanvas) stepGraph(assistantGraph, dt, thinking ? 1.5 : 1, false, assistantCanvas);
    if (gaugeCanvas) drawGauge(gaugeCanvas, energy, now);

    global.requestAnimationFrame(frame);
  }

  function setThinking(active) {
    const next = Boolean(active);
    if (thinking && !next) burst = 1;
    thinking = next;
    document.body.classList.toggle('ai-thinking', thinking);
  }

  global.NeuralFX = { setThinking };
  global.requestAnimationFrame(frame);
})(window);
