// Records the demo: runs every command for real in a copy of samples/SilentTruncation, then replays the captured
// output in a drawn terminal. Only the waiting is shortened; no line of output is written by hand.
//   node naytto/record.mjs <path to node_modules/playwright>
import { execFileSync, spawnSync } from 'node:child_process';
import { cpSync, mkdtempSync, readdirSync, realpathSync, rmSync } from 'node:fs';
import { createRequire } from 'node:module';
import { join, resolve } from 'node:path';

const { chromium } = createRequire(import.meta.url)(resolve(process.argv[2] ?? 'playwright'));
const repo = resolve(import.meta.dirname, '..');
const work = realpathSync(mkdtempSync('/tmp/menu-'));
cpSync(join(repo, 'samples/SilentTruncation'), work, { recursive: true, filter: p => !/\/(bin|obj)$/.test(p) });

const env = { ...process.env, AnalyzerSources: join(repo, 'src'), DOTNET_CLI_TELEMETRY_OPTOUT: '1', DOTNET_NOLOGO: '1' };
const sh = command => {
  const r = spawnSync('bash', ['-c', command], { cwd: work, env, encoding: 'utf8' });
  if (r.status !== 0) throw new Error(`${command}\n${r.stdout}${r.stderr}`);
  return (r.stdout + r.stderr).trim();
};
sh('git init -q && git add Program.cs && dotnet build -v q');

const steps = [
  { say: 'This check looks right.', run: "sed -n '13,17p' Program.cs", hold: 2200 },
  { say: 'The answer was cut off. The check never fired.', run: 'dotnet run --no-build', hold: 2600 },
  { say: 'The compiler says why.', run: 'dotnet build --no-incremental -v q', hold: 4200 },
  { say: 'One command fixes it.', run: 'dotnet format analyzers --diagnostics SRA001 2>/dev/null; git diff -U0 --no-color | tail -n 2', hold: 2400 },
  { say: 'Now it is caught.', run: 'dotnet run -v q', hold: 3000 },
];
// The build prints the warning twice (as it happens and in the summary); the summary is enough.
for (const s of steps) s.out = [...new Set(sh(s.run).split('\n').map(l => l.trimEnd()))].filter(l => l && !/Time Elapsed/.test(l));

const expected = [/ToString\(\) == "max_tokens"/, /Shown to the customer/, /warning SRA001/, /\+if .*Raw\(\)/, /Cut off/];
steps.forEach((s, i) => { if (!expected[i].test(s.out.join('\n'))) throw new Error(`step ${i + 1} did not show what it claims:\n${s.out.join('\n')}`); });

const size = { width: 1080, height: 1350 };
const browser = await chromium.launch();
const videoDir = mkdtempSync('/tmp/menu-video-');
const context = await browser.newContext({ viewport: size, recordVideo: { dir: videoDir, size } });
const page = await context.newPage();
await page.setContent(`<!doctype html><meta charset=utf-8><style>
  body { margin: 0; background: #14171a; color: #d5d9dc; font: 27px/1.42 ui-monospace, Menlo, monospace; }
  #t { position: absolute; inset: auto 44px 44px; } .say { color: #8d979e; margin-top: 34px; }
  .cmd::before { content: '$ '; color: #8d979e; } .cmd { color: #fff; }
  .out { white-space: pre-wrap; overflow-wrap: anywhere; }
  .warn { color: #f2c14e; } .bad { color: #ff8f7a; } .good { color: #86d993; }
</style><div id=t></div>`);

const add = (cls, text) => page.evaluate(([cls, text]) => {
  const d = document.createElement('div'); d.className = cls; d.textContent = text; document.getElementById('t').append(d);
}, [cls, text]);
const tone = line => /warning SRA001/.test(line) ? 'out warn' : /^-|Shown to the customer: /.test(line) ? 'out bad' : /^\+|^Cut off/.test(line) ? 'out good' : 'out';

await page.waitForTimeout(300);
for (const [i, s] of steps.entries()) {
  await add('say', `# ${s.say}`);
  await page.waitForTimeout(450);
  await add('cmd', s.run.replace(' 2>/dev/null', ''));
  await page.waitForTimeout(500);
  for (const line of s.out) await add(tone(line), line);
  await page.waitForTimeout(s.hold);
  if (i === 2) await page.screenshot({ path: join(repo, 'naytto/warning.png') });
}
await context.close();
await browser.close();

const webm = join(videoDir, readdirSync(videoDir)[0]);
execFileSync('ffmpeg', ['-y', '-loglevel', 'error', '-i', webm, '-c:v', 'libx264', '-pix_fmt', 'yuv420p', '-crf', '20',
  '-movflags', '+faststart', join(repo, 'naytto/silent-truncation.mp4')]);
rmSync(work, { recursive: true }); rmSync(videoDir, { recursive: true });
