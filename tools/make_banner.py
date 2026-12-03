"""Animated README banner (assets/banner.svg): drifting wave lines + the pulsing ear mark. Pure SVG/SMIL, loops forever."""
import math
from pathlib import Path

W, H = 1280, 400
EAR = "M214 168 C236 92 362 66 404 150 C440 222 404 282 364 322 C334 352 340 404 304 434 C272 460 230 446 226 412"


def wave(y0, amp, cycles, phase):
    pts = []
    for i in range(0, 241):
        x = i * (2 * W) / 240
        env = 0.55 + 0.45 * math.sin(x / (2 * W) * 4 * math.pi + phase)
        y = y0 + amp * env * math.sin(x / W * cycles * 2 * math.pi + phase)
        pts.append(f"{x:.1f},{y:.1f}")
    return "M" + " L".join(pts)


lines = []
for l in range(16):
    y0 = H * (l + 1) / 17
    dur = 14 + (l % 5) * 3
    op = 0.05 + 0.07 * ((l * 7) % 5) / 4
    lines.append(
        f'<path d="{wave(y0, 7 + (l % 4) * 4, 3 + l % 3, l * .8)}" stroke="#fff" stroke-opacity="{op:.3f}" stroke-width="1.3" fill="none">'
        f'<animateTransform attributeName="transform" type="translate" from="0 0" to="{-W} 0" dur="{dur}s" repeatCount="indefinite"/></path>')

ears = []
for i, (s, w) in enumerate([(1.0, 13), (0.75, 17.3), (0.51, 25.5), (0.28, 46.4)]):
    base = 1 - i * 0.2
    ears.append(
        f'<path d="{EAR}" transform="translate(300 262) scale({s}) translate(-300 -262)" stroke-width="{w}" opacity="{base}">'
        f'<animate attributeName="opacity" values="{base};{base * .3:.2f};{base}" dur="2.6s" begin="{i * .32:.2f}s" repeatCount="indefinite"/></path>')

svg = f'''<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 {W} {H}" width="{W}" height="{H}">
<defs>
  <radialGradient id="glow" cx="50%" cy="50%" r="50%"><stop offset="0" stop-color="#fff" stop-opacity=".10"/><stop offset="1" stop-color="#fff" stop-opacity="0"/></radialGradient>
  <linearGradient id="fade" x1="0" x2="1"><stop offset="0" stop-color="#030405"/><stop offset=".12" stop-color="#030405" stop-opacity="0"/><stop offset=".88" stop-color="#030405" stop-opacity="0"/><stop offset="1" stop-color="#030405"/></linearGradient>
</defs>
<rect width="{W}" height="{H}" rx="24" fill="#030405"/>
<g>{"".join(lines)}</g>
<rect width="{W}" height="{H}" fill="url(#fade)"/>
<circle cx="{W / 2}" cy="150" r="150" fill="url(#glow)"><animate attributeName="r" values="130;165;130" dur="5.2s" repeatCount="indefinite"/></circle>
<g transform="translate({W / 2 - 75} 70) scale(.293)">
  <rect width="512" height="512" rx="112" fill="#000"/><rect x="3" y="3" width="506" height="506" rx="109" fill="none" stroke="#2a2e35" stroke-width="6"/>
  <g fill="none" stroke="#fff" stroke-linecap="round" transform="translate(-70 -6)">{"".join(ears)}<circle cx="300" cy="262" r="10" fill="#fff"/></g>
</g>
<text x="{W / 2 + 9}" y="292" text-anchor="middle" fill="#f4f5f7" font-family="Segoe UI, Helvetica, Arial, sans-serif" font-size="40" font-weight="600" letter-spacing="18">HEADROOM</text>
<text x="{W / 2}" y="332" text-anchor="middle" fill="#7f8691" font-family="Segoe UI, Helvetica, Arial, sans-serif" font-size="17">Make any headphones sound expensive.</text>
<rect x="{W / 2 - 34}" y="352" width="68" height="3" rx="1.5" fill="#c6ff3d"><animate attributeName="width" values="20;68;20" dur="2.6s" repeatCount="indefinite"/><animate attributeName="x" values="{W / 2 - 10};{W / 2 - 34};{W / 2 - 10}" dur="2.6s" repeatCount="indefinite"/></rect>
</svg>'''

out = Path(__file__).resolve().parent.parent / "assets" / "banner.svg"
out.write_text(svg, encoding="utf-8")
print("wrote", out, len(svg) // 1024, "KB")
