'use strict';
(function (global) {
  const reducedMotion = global.matchMedia && global.matchMedia('(prefers-reduced-motion: reduce)').matches;
  let thinking = false;
  let energy = 0;
  let burst = 0;
  let pulseTimer = 0;
  let lastTime = performance.now();
  let rafId = 0;

  function createGraph(nodeCount, maxDist) {
    const nodes = Array.from({ length: nodeCount }, () => ({
      x: 0.06 + Math.random() * 0.88,
      y: 0.06 + Math.random() * 0.88,
      vx: (Math.random() - 0.5) * 0.00024,
      vy: (Math.random() - 0.5) * 0.00024,
      r: 1.5 + Math.random() * 1.8,
      phase: Math.random() * Math.PI * 2,
      glow: 0
    }));
    return { nodes, pulses: [], maxDist };
  }

  const sidebarGraph = createGraph(28, 0.28);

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

  function renderNetwork(graph, dt, active, canvas) {
    const sized = resizeCanvas(canvas);
    if (!sized || !sized.ctx) return;
    const { ctx, w, h } = sized;
    ctx.clearRect(0, 0, w, h);

    const nodes = graph.nodes;
    const moveScale = (!reducedMotion && active) ? dt * (thinking ? 2.2 : 0.6) : 0;
    for (const n of nodes) {
      if (moveScale > 0) {
        n.x += n.vx * moveScale;
        n.y += n.vy * moveScale;
        if (n.x < 0.05 || n.x > 0.95) n.vx *= -1;
        if (n.y < 0.05 || n.y > 0.95) n.vy *= -1;
        n.x = Math.min(0.95, Math.max(0.05, n.x));
        n.y = Math.min(0.95, Math.max(0.05, n.y));
        n.phase += dt * 0.0045;
      }
      n.glow *= active ? Math.pow(0.93, dt / 16) : 0;
    }

    const edges = [];
    const maxDistPx = Math.min(w, h) * graph.maxDist * 1.45;
    for (let i = 0; i < nodes.length; i++) {
      for (let j = i + 1; j < nodes.length; j++) {
        const dist = Math.hypot((nodes[i].x - nodes[j].x) * w, (nodes[i].y - nodes[j].y) * h);
        if (dist < maxDistPx) edges.push([i, j, 1 - dist / maxDistPx]);
      }
    }

    const edgeAlphaBase = thinking ? 0.34 : (energy > 0.02 ? 0.14 + energy * 0.18 : 0.08);
    ctx.lineWidth = thinking ? 1.2 : 0.85;
    for (const [i, j, strength] of edges) {
      const a = nodes[i], b = nodes[j];
      ctx.strokeStyle = `rgba(143, 214, 173, ${(edgeAlphaBase * strength).toFixed(3)})`;
      ctx.beginPath();
      ctx.moveTo(a.x * w, a.y * h);
      ctx.lineTo(b.x * w, b.y * h);
      ctx.stroke();
    }

    if (!reducedMotion && thinking && edges.length > 0 && Math.random() < 0.36 * (dt / 16)) {
      const pick = edges[Math.floor(Math.random() * edges.length)];
      const forward = Math.random() > 0.5;
      graph.pulses.push({
        from: forward ? pick[0] : pick[1],
        to: forward ? pick[1] : pick[0],
        t: 0,
        speed: 0.0024 * (0.8 + Math.random() * 0.6)
      });
      if (graph.pulses.length > 36) graph.pulses.shift();
    }

    if (!active) graph.pulses.length = 0;

    for (let p = graph.pulses.length - 1; p >= 0; p--) {
      const pulse = graph.pulses[p];
      pulse.t += pulse.speed * dt * (thinking ? 1.45 : 1);
      if (pulse.t >= 1) {
        nodes[pulse.to].glow = 1;
        graph.pulses.splice(p, 1);
        continue;
      }
      const a = nodes[pulse.from], b = nodes[pulse.to];
      const px = (a.x + (b.x - a.x) * pulse.t) * w;
      const py = (a.y + (b.y - a.y) * pulse.t) * h;
      const tailT = Math.max(0, pulse.t - 0.18);

      ctx.strokeStyle = 'rgba(183, 220, 139, 0.78)';
      ctx.lineWidth = 1.7;
      ctx.beginPath();
      ctx.moveTo((a.x + (b.x - a.x) * tailT) * w, (a.y + (b.y - a.y) * tailT) * h);
      ctx.lineTo(px, py);
      ctx.stroke();

      ctx.fillStyle = 'rgba(222, 252, 184, 0.96)';
      ctx.beginPath();
      ctx.arc(px, py, 2.7, 0, Math.PI * 2);
      ctx.fill();
    }

    for (const n of nodes) {
      const nx = n.x * w, ny = n.y * h;
      const glow = active ? Math.max(n.glow, thinking ? (0.4 + 0.4 * Math.sin(n.phase)) * 0.55 : 0) : 0;
      if (glow > 0.1) {
        ctx.fillStyle = `rgba(183, 220, 139, ${(glow * 0.28).toFixed(3)})`;
        ctx.beginPath();
        ctx.arc(nx, ny, n.r + 4 + glow * 3, 0, Math.PI * 2);
        ctx.fill();
      }
      const baseAlpha = active ? 0.28 + glow * 0.62 : 0.16;
      ctx.fillStyle = `rgba(183, 220, 139, ${baseAlpha.toFixed(3)})`;
      ctx.beginPath();
      ctx.arc(nx, ny, n.r + glow * 0.6, 0, Math.PI * 2);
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

    if (pct <= 0.005) return;

    const fillW = Math.max(6, barW * pct);
    const grad = ctx.createLinearGradient(pad, 0, pad + barW, 0);
    grad.addColorStop(0, '#3a9d78');
    grad.addColorStop(0.65, '#86cb89');
    grad.addColorStop(1, '#d2f59d');
    ctx.fillStyle = grad;
    ctx.beginPath();
    ctx.roundRect(pad, pad, fillW, barH, 5);
    ctx.fill();

    if (!reducedMotion && thinking) {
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
      ? 0.86 + 0.11 * Math.sin(now * 0.0045)
      : (burst > 0.05 ? 0.96 : 0);
    burst *= Math.pow(0.9, dt / 16);
    energy += (target - energy) * Math.min(1, dt * (thinking ? 0.008 : 0.007));

    const active = thinking || energy > 0.015 || sidebarGraph.pulses.length > 0;
    if (!active) {
      energy = 0;
      burst = 0;
    }

    const stateEl = document.getElementById('neural-state');
    if (stateEl && (pulseTimer > 90 || !active)) {
      pulseTimer = 0;
      const pctInt = Math.round(energy * 100);
      stateEl.textContent = thinking ? `Συνάψεις · ${pctInt}%` : (active ? `Ολοκληρώθηκε` : 'Αδρανές');
    }

    const sidebarCanvas = document.getElementById('neural-sidebar-canvas');
    const gaugeCanvas = document.getElementById('neural-gauge-canvas');
    if (sidebarCanvas) renderNetwork(sidebarGraph, dt, active, sidebarCanvas);
    if (gaugeCanvas) drawGauge(gaugeCanvas, energy, now);

    if (active) {
      rafId = global.requestAnimationFrame(frame);
    } else {
      rafId = 0;
    }
  }

  function wake() {
    if (!rafId) {
      lastTime = performance.now();
      rafId = global.requestAnimationFrame(frame);
    }
  }

  function setThinking(active) {
    const next = Boolean(active);
    if (thinking && !next) burst = 1;
    thinking = next;
    document.body.classList.toggle('ai-thinking', thinking);
    wake();
  }

  global.addEventListener('resize', wake);
  global.addEventListener('DOMContentLoaded', wake);
  global.NeuralFX = { setThinking };
})(window);
