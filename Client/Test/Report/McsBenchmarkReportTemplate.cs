#if DEBUG
namespace MiyakoCarryService.Client.Test.Report
{
    /// <summary>
    /// 报告查看器（自包含单文件 HTML）。由 <see cref="McsBenchmarkReportWriter"/> 落盘成
    /// `report.html`（拖入任意多份 `run-*.json` 做跨次对比）与 `report-latest.html`（把最近一次结果内联进去，双击即看）。
    ///
    /// **注意**：整份内容是用 C# 逐字字符串（`@"..."`）保存的，所以 HTML 属性与 JS 字符串**一律用单引号**。
    /// 往里加东西时**不要引入双引号** —— 那会让逐字字符串里的 `""` 转义变得极易出错。
    /// </summary>
    internal static class McsBenchmarkReportTemplate
    {
        /// <summary>内联注入点：生成 `report-latest.html` 时会被替换成把 JSON 推进 RUNS 的脚本。</summary>
        public const string InlineMarker = "/*__Mcs_BENCHMARK_INLINE__*/";

        /// <summary>
        /// 把最近一次的载荷内联进去，得到可以直接双击打开的版本。
        ///
        /// ⚠️ **这里只 push，不调 `render()`** —— 脚本末尾本来就有一句 `render();`。
        /// 曾经在这里多写了一句 `render();`，结果生成的文件里它在 `let diffResult = '';` **之前**执行，
        /// 触发 `ReferenceError: Cannot access 'diffResult' before initialization`（`let` 的 TDZ），
        /// 整个 `&lt;script&gt;` 当场中止：既不渲染数据，连末尾的拖拽/选择文件监听器都没注册上 ——
        /// 表现就是"双击打开一片空白、也拖不进 JSON"。多这一句没有任何收益，只会踩这个坑。
        /// </summary>
        public static string BuildLatest(string payloadJson)
        {
            return Html.Replace(InlineMarker, "RUNS.push(" + payloadJson + ");");
        }

        public const string Html = @"<!DOCTYPE html>
<html lang='zh-CN'>
<head>
<meta charset='utf-8'>
<meta name='viewport' content='width=device-width, initial-scale=1'>
<title>Mcs 基准测试报告</title>
<style>
:root {
  --bg:#1e1f22; --panel:#2b2d31; --panel2:#313338; --line:#3f4147;
  --fg:#e6e6e6; --muted:#a0a4ab; --ok:#4caf50; --bad:#e05252; --warn:#d9a13b; --accent:#5b9bd5;
}
* { box-sizing:border-box; }
body { margin:0; background:var(--bg); color:var(--fg);
       font:13px/1.55 'Segoe UI','Microsoft YaHei',sans-serif; }
header { padding:10px 16px; border-bottom:1px solid var(--line); background:var(--panel);
         position:sticky; top:0; z-index:5; }
h1 { font-size:15px; margin:0 0 4px; }
h2 { font-size:13px; margin:14px 0 6px; color:var(--accent); }
h3 { font-size:13px; margin:12px 0 4px; }
.hint { color:var(--muted); font-size:12px; }
main { display:flex; align-items:flex-start; }
#side { width:300px; min-width:300px; border-right:1px solid var(--line); padding:10px;
        max-height:calc(100vh - 74px); overflow:auto; }
#content { flex:1; padding:12px 16px; max-height:calc(100vh - 74px); overflow:auto; }
button { background:var(--panel2); color:var(--fg); border:1px solid var(--line);
         border-radius:4px; padding:4px 8px; cursor:pointer; font-size:12px; }
button:hover { border-color:var(--accent); }
button.on { border-color:var(--accent); background:#33415b; }
select { background:var(--panel2); color:var(--fg); border:1px solid var(--line); border-radius:4px; padding:4px; }
.card { background:var(--panel); border:1px solid var(--line); border-radius:6px;
        padding:8px 10px; margin:6px 0; cursor:pointer; }
.card.sel { border-color:var(--accent); }
.card .id { font-family:Consolas,monospace; font-size:12px; }
.kv { color:var(--muted); font-size:12px; }
table { border-collapse:collapse; width:100%; margin:6px 0; }
th,td { border:1px solid var(--line); padding:4px 6px; text-align:left; vertical-align:top; font-size:12px; }
th { background:var(--panel2); color:var(--muted); font-weight:600; }
tr.bad td { background:#3a2526; }
tr.ok td { }
.mono { font-family:Consolas,monospace; }
.tag { display:inline-block; border-radius:3px; padding:0 5px; font-size:11px; margin-right:4px; }
.tag.ok { background:#22432a; color:#8fdc9b; }
.tag.bad { background:#4a2528; color:#f0a0a0; }
.tag.warn { background:#4a3d22; color:#e8c98a; }
pre { background:var(--panel2); border:1px solid var(--line); border-radius:4px;
      padding:6px 8px; margin:4px 0; white-space:pre-wrap; word-break:break-all; font-size:12px; }
#drop { border:1px dashed var(--line); border-radius:6px; padding:14px; text-align:center;
        color:var(--muted); margin-bottom:8px; }
#drop.hot { border-color:var(--accent); color:var(--fg); }
.diffup { color:#8fdc9b; }
.diffdown { color:#f0a0a0; }
.tl { font-family:Consolas,monospace; font-size:12px; }
</style>
</head>
<body>
<header>
  <h1>Mcs 基准测试报告</h1>
  <div class='hint' id='hint'>把一份或多份 <span class='mono'>run-*.json</span> 拖到这里（或点下面的按钮选择）。多份可以做跨次对比。</div>
</header>
<main>
  <div id='side'>
    <div id='drop'>
      拖入 run-*.json<br>
      <input type='file' id='picker' accept='.json,application/json' multiple style='margin-top:8px;width:100%'>
    </div>
    <div id='runlist'></div>
    <div id='diffbox' style='display:none'>
      <h2>跨次对比</h2>
      <div class='hint'>基准：<br>
        <select id='diffA'></select>
      </div>
      <div class='hint' style='margin-top:4px'>对照：<br>
        <select id='diffB'></select>
      </div>
      <div style='margin-top:6px'><button id='diffgo'>对比</button></div>
    </div>
  </div>
  <div id='content'><div class='hint'>还没有载入任何结果。</div></div>
</main>
<script>
const RUNS = [];
const EMPTY = [];
// 跨次对比的正文（由 diffgo 写入）。故意声明在内联注入点之前：
// 这样即使将来有人在注入点又加了一句 render()，也不会踩 let 的 TDZ。
let diffResult = '';

/*__Mcs_BENCHMARK_INLINE__*/

function esc(v) {
  return String(v === undefined || v === null ? '' : v)
    .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;');
}

function allTests(run) {
  const out = [];
  const phases = run.phases || {};
  for (const key of Object.keys(phases)) {
    for (const t of (phases[key] || [])) {
      out.push({ phase: key, test: t });
    }
  }
  return out;
}

function runStats(run) {
  let pass = 0, fail = 0, checks = 0;
  const failed = [];
  for (const item of allTests(run)) {
    if (item.test.passed) { pass++; } else { fail++; failed.push(item.test.testId); }
    checks += (item.test.checks || []).length;
  }
  return { pass: pass, fail: fail, checks: checks, failed: failed };
}

function runLabel(run) {
  return (run.runId || '?') + (run.session && run.session.role ? ' @' + run.session.role : '');
}

function addRun(run) {
  if (!run || !run.runId) { return; }
  if (RUNS.some(r => r.runId === run.runId)) { return; }
  RUNS.push(run);
  render();
}

function loadFile(file) {
  const reader = new FileReader();
  reader.onload = () => {
    try { addRun(JSON.parse(reader.result)); }
    catch (err) { alert('解析 ' + file.name + ' 失败：' + err.message); }
  };
  reader.readAsText(file, 'utf-8');
}

/* ---------------- 侧栏 ---------------- */

let selected = 0;

function renderSide() {
  const list = document.getElementById('runlist');
  if (RUNS.length === 0) { list.innerHTML = ''; return; }
  let html = '<h2>已载入 ' + RUNS.length + ' 份</h2>';
  RUNS.forEach((run, i) => {
    const s = runStats(run);
    const cls = 'card' + (i === selected ? ' sel' : '');
    html += '<div class=' + q(cls) + ' data-i=' + q(i) + '>' +
      '<div class=id>' + esc(runLabel(run)) + '</div>' +
      '<div class=kv>' + esc(run.utc || '') + '</div>' +
      '<div><span class=' + q('tag ' + (s.fail === 0 ? 'ok' : 'bad')) + '>' +
      (s.fail === 0 ? '全通过' : s.fail + ' 项未通过') + '</span>' +
      '<span class=kv>' + s.pass + ' 通过 / ' + s.checks + ' 断言</span></div>' +
      '</div>';
  });
  list.innerHTML = html;
  for (const el of list.querySelectorAll('.card')) {
    el.addEventListener('click', () => { selected = Number(el.getAttribute('data-i')); render(); });
  }

  const box = document.getElementById('diffbox');
  box.style.display = RUNS.length >= 2 ? 'block' : 'none';
  if (RUNS.length >= 2) {
    const opts = RUNS.map((r, i) => '<option value=' + q(i) + '>' + esc(runLabel(r)) + '</option>').join('');
    const a = document.getElementById('diffA');
    const b = document.getElementById('diffB');
    if (a.dataset.ready !== '1') {
      a.innerHTML = opts; b.innerHTML = opts;
      a.value = '0'; b.value = String(RUNS.length - 1);
      a.dataset.ready = '1';
    }
  }
}

function q(v) { return String.fromCharCode(39) + esc(v) + String.fromCharCode(39); }

/* ---------------- 正文 ---------------- */

function renderRun(run) {
  const s = runStats(run);
  let html = '<h2>' + esc(runLabel(run)) + '</h2>';
  html += '<div class=kv>utc=' + esc(run.utc || '') + ' · 程序集=' + esc(run.assemblyVersion || '') +
    ' · 地图=' + esc((run.raid || {}).location || '') + '</div>';
  if (run.session) {
    html += '<div class=kv>角色=' + esc(run.session.role || '') +
      ' · 护航分布=' + esc(run.session.botPlayerDistribution || '') +
      ' · 本机护航=' + esc(run.session.localBotPlayerCount) + ' / 对端=' + esc(run.session.remoteBotPlayerCount) + '</div>';
  }
  html += '<div style=\'margin:8px 0\'>' +
    '<span class=' + q('tag ' + (s.fail === 0 ? 'ok' : 'bad')) + '>' +
    (s.fail === 0 ? '全通过' : s.fail + ' 项未通过') + '</span>' +
    '<span class=kv>' + s.pass + ' 项通过 / ' + s.checks + ' 条断言</span></div>';

  const phases = run.phases || {};
  for (const key of Object.keys(phases)) {
    const tests = phases[key] || [];
    if (tests.length === 0) { continue; }
    html += '<h3>' + esc(key) + '（' + tests.length + ' 项）</h3>';
    html += '<table><tr><th>测试项</th><th>轮次</th><th>结果</th><th>耗时</th><th>断言</th></tr>';
    for (const t of tests) {
      const count = (t.checks || []).length;
      html += '<tr class=' + q(t.passed ? 'ok' : 'bad') + '><td class=mono>' + esc(t.testId) + '</td>' +
        '<td>' + esc(t.round ? ('第 ' + t.round + ' 次转移后') : '首轮') + '</td>' +
        '<td><span class=' + q('tag ' + (t.passed ? 'ok' : 'bad')) + '>' +
        (t.passed ? '通过' : '未通过') + '</span></td>' +
        '<td>' + esc((t.durationSeconds || 0).toFixed(1)) + 's</td>' +
        '<td>' + esc(t.passedCount) + '/' + esc(count) + '</td></tr>';
    }
    html += '</table>';

    for (const t of tests) {
      const roundTag = t.round ? ('（第 ' + t.round + ' 次转移后）') : '';
      html += '<h3 class=mono>' + esc(t.testId) + esc(roundTag) + ' <span class=kv>' + esc(t.title || '') + '</span></h3>';
      html += '<table><tr><th>断言</th><th>结果</th><th>时间</th><th>证据</th></tr>';
      for (const c of (t.checks || [])) {
        html += '<tr class=' + q(c.passed ? 'ok' : 'bad') + '>' +
          '<td class=mono>' + esc(c.id) + '<div class=kv>' + esc(c.description || '') + '</div></td>' +
          '<td><span class=' + q('tag ' + (c.passed ? 'ok' : 'bad')) + '>' + (c.passed ? 'PASS' : 'FAIL') + '</span></td>' +
          '<td>' + esc(c.elapsedSeconds >= 0 ? '+' + c.elapsedSeconds.toFixed(2) + 's' : '') + '</td>' +
          '<td>' + esc(c.evidence || '') + '</td></tr>';
      }
      html += '</table>';
    }
  }

  const coverage = run.coverage || {};
  const triggered = coverage.triggered || [];
  html += '<h3>决策覆盖（本次共触发 ' + triggered.length + ' 种）</h3>';
  html += '<div>' + triggered.map(r => '<span class=' + q('tag warn') + '>' + esc(r) + '</span>').join('') + '</div>';

  const branches = coverage.branches || {};
  const branchLayers = [
    ['decision', '决策层 GetNextAction 的 return'],
    ['action', '动作层 各 Logic 的 Update 出口'],
    ['endAction', '收尾层 End* / IsCurrentActionEnding'],
    ['entry', '进入层 方法是否被调用（诊断）']
  ];
  html += '<h3>分支覆盖（分母 / 命中 / 从未触发）</h3>';
  html += '<table><tr><th>层</th><th>分母</th><th>命中</th><th>从未触发</th></tr>';
  for (const pair of branchLayers) {
    const layer = branches[pair[0]] || {};
    const hit = layer.hit || [];
    const never = layer.never || [];
    const universe = layer.universe !== undefined ? layer.universe : (hit.length + never.length);
    html += '<tr><td>' + esc(pair[1]) + '</td><td class=mono>' + universe + '</td>' +
      '<td class=mono>' + hit.length + '</td><td>' +
      (never.length === 0
        ? '<span class=' + q('tag ok') + '>全部点亮</span>'
        : '<details><summary>' + never.length + ' 条</summary><div>' +
          never.map(n => '<span class=' + q('tag bad') + '>' + esc(n) + '</span>').join('') +
          '</div></details>') +
      '</td></tr>';
  }
  html += '</table>';
  html += '<div class=hint>分母指纹 manifestHash = '
    + esc(coverage.manifestHash || '（无）') + ' —— 变了说明生产侧分支数/顺序有变，历史覆盖率不可直接比</div>';

  const executed = coverage.executedLogics || [];
  html += '<div class=hint>本局真的被执行过的 action（' + executed.length + ' 个）：' +
    esc(executed.join(', ')) + '</div>';

  const timeline = run.actionTimeline || [];
  html += '<h3>动作时间线（' + timeline.length + ' 条）</h3>';
  if (timeline.length === 0) {
    html += '<div class=hint>没有采到动作。</div>';
  } else {
    const byBot = {};
    for (const rec of timeline) {
      (byBot[rec.bot] = byBot[rec.bot] || []).push(rec);
    }
    for (const bot of Object.keys(byBot)) {
      const rows = byBot[bot].map(r => '<div class=tl>+' + Number(r.t).toFixed(2) + 's  ' +
        esc(r.reason) + '  (' + esc(r.logic) + ')</div>').join('');
      html += '<h3 class=mono>' + esc(bot) + '</h3>' + rows;
    }
  }
  return html;
}

/* ---------------- 跨次对比 ---------------- */

function collectChecks(run) {
  const map = {};
  for (const item of allTests(run)) {
    for (const c of (item.test.checks || [])) {
      // 转移次数可配 1~5：同一个测试项会出多条同名结果，键里必须带上轮次，否则后一轮会盖掉前一轮
      const roundPart = item.test.round ? ('r' + item.test.round + '#') : '';
      map[item.test.testId + '#' + roundPart + c.id] = c.passed;
    }
  }
  return map;
}

function renderDiff(a, b) {
  const ca = collectChecks(a);
  const cb = collectChecks(b);
  const keys = Array.from(new Set(Object.keys(ca).concat(Object.keys(cb)))).sort();
  const changed = keys.filter(k => ca[k] !== undefined && cb[k] !== undefined && ca[k] !== cb[k]);
  const onlyA = keys.filter(k => ca[k] !== undefined && cb[k] === undefined);
  const onlyB = keys.filter(k => ca[k] === undefined && cb[k] !== undefined);

  const ra = new Set((a.coverage || {}).triggered || EMPTY);
  const rb = new Set((b.coverage || {}).triggered || EMPTY);
  const lostReasons = Array.from(ra).filter(r => !rb.has(r)).sort();
  const newReasons = Array.from(rb).filter(r => !ra.has(r)).sort();

  let html = '<h2>跨次对比</h2>';
  html += '<div class=kv>基准 ' + esc(runLabel(a)) + ' → 对照 ' + esc(runLabel(b)) + '</div>';

  html += '<h3>断言结果变化（' + changed.length + '）</h3>';
  if (changed.length === 0) {
    html += '<div class=hint>没有断言在两次之间改变结果。</div>';
  } else {
    html += '<table><tr><th>断言</th><th>基准</th><th>对照</th></tr>';
    for (const k of changed) {
      const cls = cb[k] ? 'diffup' : 'diffdown';
      html += '<tr><td class=mono>' + esc(k) + '</td><td>' + (ca[k] ? 'PASS' : 'FAIL') +
        '</td><td class=' + q(cls) + '>' + (cb[k] ? 'PASS' : 'FAIL') + '</td></tr>';
    }
    html += '</table>';
  }

  html += '<h3>只在一侧出现的断言</h3>';
  html += '<div>基准独有 ' + onlyA.length + ' 条，对照独有 ' + onlyB.length + ' 条</div>';
  if (onlyA.length) { html += '<pre>' + onlyA.map(esc).join('\n') + '</pre>'; }
  if (onlyB.length) { html += '<pre>' + onlyB.map(esc).join('\n') + '</pre>'; }

  html += '<h3>决策覆盖变化</h3>';
  html += '<div>对照里<b>不再触发</b>的（' + lostReasons.length + '）：<pre>' +
    (lostReasons.length ? lostReasons.map(esc).join('\n') : '（无）') + '</pre></div>';
  html += '<div>对照里<b>新触发</b>的（' + newReasons.length + '）：<pre>' +
    (newReasons.length ? newReasons.map(esc).join('\n') : '（无）') + '</pre></div>';
  return html;
}

/* ---------------- 渲染入口 ---------------- */

function render() {
  renderSide();
  const content = document.getElementById('content');
  if (RUNS.length === 0) {
    content.innerHTML = '<div class=hint>还没有载入任何结果。</div>';
    return;
  }
  let html = diffResult;
  html += renderRun(RUNS[Math.min(selected, RUNS.length - 1)]);
  content.innerHTML = html;
  content.scrollTop = 0;
}

document.getElementById('picker').addEventListener('change', ev => {
  for (const f of ev.target.files) { loadFile(f); }
});
const drop = document.getElementById('drop');
drop.addEventListener('dragover', ev => { ev.preventDefault(); drop.classList.add('hot'); });
drop.addEventListener('dragleave', () => drop.classList.remove('hot'));
drop.addEventListener('drop', ev => {
  ev.preventDefault();
  drop.classList.remove('hot');
  for (const f of ev.dataTransfer.files) { loadFile(f); }
});
document.getElementById('diffgo').addEventListener('click', () => {
  const a = RUNS[Number(document.getElementById('diffA').value)];
  const b = RUNS[Number(document.getElementById('diffB').value)];
  diffResult = renderDiff(a, b);
  selected = RUNS.length - 1;
  render();
  document.getElementById('content').scrollTop = 0;
});

render();
</script>
</body>
</html>
";
    }
}
#endif
