import { readFileSync, writeFileSync } from 'node:fs';

// Documentation-only charts. Run from any working directory with Node.js.
const asset = (name) => new URL(name, import.meta.url);
const font = 'Arial, Helvetica, sans-serif';
const palette = { ink: '#172d38', muted: '#4b6571', grid: '#dce6e9', teal: '#216b59', blue: '#386b9d' };
const label = (x, y, value, options = '') =>
  `<text x="${x}" y="${y}" ${options}>${value}</text>`;
const line = (x1, y1, x2, y2, options = '') =>
  `<line x1="${x1}" y1="${y1}" x2="${x2}" y2="${y2}" ${options}/>`;
const money = (value) => value.toLocaleString('en-US', { minimumFractionDigits: 2, maximumFractionDigits: 2 });

function writeChart(name, height, title, description, body) {
  const svg = `<svg xmlns="http://www.w3.org/2000/svg" width="1000" height="${height}" viewBox="0 0 1000 ${height}" role="img" aria-labelledby="title desc">
  <title id="title">${title}</title><desc id="desc">${description}</desc>
  <rect x="1" y="1" width="998" height="${height - 2}" rx="12" fill="#ffffff" stroke="${palette.grid}"/>
  <g font-family="${font}" font-size="17" fill="${palette.ink}">
  ${body.join('\n  ')}
  </g>
</svg>\n`;
  writeFileSync(asset(name), svg, 'utf8');
}

// Source: docs/STATUS.md, issue #62 production verification, release v0.2.5.
const timings = [
  { name: 'Previous full status', seconds: 984, color: '#78909b' },
  { name: 'Optimized full status', seconds: 14.093, color: palette.blue },
  { name: 'Incremental status', seconds: 3.226, color: palette.teal },
];
const timeX = (seconds) => 300 + Math.log10(seconds) / 3 * 590;
const timingBody = [
  label(36, 45, 'Historical verification | Production', 'font-size="26" font-weight="bold"'),
  label(36, 76, 'BTCUSDT · ~4.9 million candles · v0.2.5 · 1 Jan 2027', `fill="${palette.muted}"`),
];
for (const tick of [1, 10, 100, 1000]) {
  const x = timeX(tick);
  timingBody.push(line(x, 101, x, 286, `stroke="${palette.grid}"`),
    label(x, 310, String(tick), 'text-anchor="middle" font-size="14"'));
}
for (const [index, timing] of timings.entries()) {
  const y = 115 + index * 64;
  const end = timeX(timing.seconds);
  timingBody.push(label(36, y + 22, timing.name, 'font-weight="bold"'),
    `<rect x="300" y="${y}" width="${(end - 300).toFixed(2)}" height="32" rx="4" fill="${timing.color}"/>`,
    label(end + 10, y + 22, `${timing.seconds} s`, 'font-size="15" font-weight="bold"'));
}
timingBody.push(label(595, 338, 'Elapsed wall time in seconds (log scale, lower is better)', 'text-anchor="middle" font-size="15"'),
  label(36, 377, `Full: ${(984 / 14.093).toFixed(1)}× faster · Incremental: ${(984 / 3.226).toFixed(1)}× faster · Verification metadata: 120 KiB`, `fill="${palette.teal}" font-size="17" font-weight="bold"`));
writeChart('verification-performance.svg', 405, 'Production historical verification performance',
  'Previous full 984 seconds, optimized full 14.093 seconds, incremental 3.226 seconds. Horizontal axis is logarithmic.', timingBody);

// Actual persisted hourly mark-to-market equity of mean-reversion run MR-H1-5.
const csv = readFileSync(asset('data/equity-btc-eur-h1-2025.csv'), 'utf8').trim().split(/\r?\n/);
if (csv.shift() !== 'unix_seconds,equity_eur') throw new Error('Unexpected equity CSV header');
const points = csv.map((row) => {
  const [seconds, equity] = row.split(',').map(Number);
  if (!Number.isFinite(seconds) || !Number.isFinite(equity)) throw new Error('Invalid equity point');
  return { seconds, equity };
});
const start = Date.UTC(2025, 0, 1) / 1000;
const end = Date.UTC(2025, 6, 1) / 1000;
if (points.length !== 4344 || points.some((point, index) => point.seconds !== start + (index + 1) * 3600) || points.at(-1).seconds !== end) {
  throw new Error('Equity points must cover every completed hour in H1 2025');
}
const initial = 10000;
const final = points.at(-1).equity;
if (Math.abs(final - 10233.796764704447) > 0.000001) throw new Error('Equity does not match the recorded result');
const min = Math.floor(Math.min(initial, ...points.map((point) => point.equity)) / 100) * 100;
const max = Math.ceil(Math.max(initial, ...points.map((point) => point.equity)) / 100) * 100;
const x = (seconds) => 104 + (seconds - start) / (end - start) * 824;
const y = (equity) => 350 - (equity - min) / (max - min) * 238;
const equityBody = [
  label(36, 45, 'BTC-EUR | Simulated equity', 'font-size="26" font-weight="bold"'),
  label(36, 76, 'Mean reversion · Coinbase hourly candles · January–June 2025', `fill="${palette.muted}"`),
  label(104, 100, 'Equity (EUR)', `font-size="14" fill="${palette.muted}"`),
];
for (let value = min; value <= max; value += 100) {
  equityBody.push(line(104, y(value), 928, y(value), `stroke="${palette.grid}"`),
    label(92, y(value) + 5, value.toLocaleString('en-US'), 'text-anchor="end" font-size="14"'));
}
for (const [index, month] of ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul'].entries()) {
  const position = x(Date.UTC(2025, index, 1) / 1000);
  equityBody.push(line(position, 112, position, 350, `stroke="${palette.grid}"`),
    label(position, 372, month, 'text-anchor="middle" font-size="14"'));
}
const plotted = [{ seconds: start, equity: initial }, ...points];
const path = plotted.map((point, index) => `${index === 0 ? 'M' : 'L'}${x(point.seconds).toFixed(2)},${y(point.equity).toFixed(2)}`).join(' ');
equityBody.push(line(104, y(initial), 928, y(initial), `stroke="${palette.muted}" stroke-dasharray="5 5"`),
  `<path d="${path}" fill="none" stroke="${palette.teal}" stroke-width="2.2" stroke-linejoin="round"/>`,
  `<circle cx="928" cy="${y(final)}" r="4" fill="${palette.teal}"/>`,
  label(918, y(final) - 13, `€${money(final)}`, `text-anchor="end" font-size="16" font-weight="bold" fill="${palette.teal}"`),
  label(104, 407, `Initial €${money(initial)} · Final €${money(final)} · Return +${((final / initial - 1) * 100).toFixed(2)}% · Max drawdown 2.14%`, 'font-size="16" font-weight="bold"'),
  label(104, 436, '4,344 persisted hourly observations + initial capital · Development experiment, after simulated fees and slippage', `font-size="13" fill="${palette.muted}"`));
writeChart('equity-btc-eur-h1-2025.svg', 460, 'Mean-reversion simulation equity, BTC-EUR H1 2025',
  'Actual persisted hourly mark-to-market values. Initial capital 10,000 EUR, final equity 10,233.80 EUR, return 2.34 percent, max drawdown 2.14 percent.', equityBody);
