using System.Text;
using System.Text.Json;

namespace TestConfidenceAgent.Core.Reporting;

/// <summary>
/// Renders our own self-contained, dependency-free per-repo mutant view (<c>mutants-view.html</c>):
/// a file list ranked by surviving mutants, a line-numbered source view that highlights where
/// mutants landed, and a click-through panel showing each mutant's type, status, original code and
/// the replacement Stryker substituted. Built from the standard collected JSON, so it works in
/// report-only mode. Complements the official mutation-testing-elements explorer with a leaner,
/// survivor-focused lens that we fully control.
/// </summary>
public sealed class MutantViewRenderer
{
    public string Render(RepoMutants repo)
    {
        // Compact data model embedded for the client app. Only files that carry mutants are included.
        var model = new
        {
            repo = repo.RepoPath,
            survived = repo.Survived,
            killed = repo.Killed,
            total = repo.Total,
            files = repo.Files.Where(f => f.Mutants.Count > 0).Select(f => new
            {
                p = f.DisplayPath,
                src = f.Source,
                s = f.Survived,
                k = f.Killed,
                n = f.Mutants.Count,
                m = f.Mutants.Select(m => new
                {
                    mu = m.MutatorName,
                    st = m.Status,
                    r = m.Replacement,
                    sl = m.StartLine,
                    sc = m.StartColumn,
                    el = m.EndLine,
                    ec = m.EndColumn,
                    why = m.StatusReason,
                }),
            }),
        };

        var json = JsonSerializer.Serialize(model);
        var title = System.Net.WebUtility.HtmlEncode(repo.RepoPath);

        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\">");
        sb.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        sb.Append("<title>Mutants — ").Append(title).Append("</title><style>").Append(Css).Append("</style></head><body>");
        sb.Append("<div id=\"app\"></div>");
        sb.Append("<script>const DATA=").Append(json).Append(";</script>");
        sb.Append("<script>").Append(Js).Append("</script>");
        sb.Append("</body></html>");
        return sb.ToString();
    }

    private const string Css =
        """
        :root{color-scheme:light dark}
        *{box-sizing:border-box}
        body{margin:0;font-family:-apple-system,Segoe UI,Roboto,Helvetica,Arial,sans-serif;color:#1b1b1b;background:#fafafa}
        header{padding:.8rem 1.2rem;border-bottom:1px solid #e0e0e0;background:#fff;position:sticky;top:0;z-index:5}
        header h1{margin:0;font-size:1.05rem}
        header .counts{font-size:.85rem;color:#666;margin-top:.2rem}
        .pill{display:inline-block;border-radius:10px;padding:.05rem .5rem;font-size:.78rem;font-weight:600;margin-right:.4rem}
        .pill.s{background:#ffe3e3;color:#cf222e}.pill.k{background:#e6ffed;color:#1a7f37}.pill.t{background:#eef;color:#555}
        .layout{display:flex;height:calc(100vh - 64px)}
        .files{width:340px;min-width:240px;overflow:auto;border-right:1px solid #e5e5e5;background:#fff}
        .files .toolbar{padding:.5rem .75rem;border-bottom:1px solid #eee;position:sticky;top:0;background:#fff}
        .files input{width:100%;padding:.35rem .5rem;border:1px solid #ddd;border-radius:6px;font-size:.85rem}
        .file{padding:.4rem .75rem;border-bottom:1px solid #f3f3f3;cursor:pointer;font-size:.82rem;display:flex;justify-content:space-between;gap:.5rem}
        .file:hover{background:#f6f8fa}.file.active{background:#eaf2ff}
        .file .path{overflow:hidden;text-overflow:ellipsis;white-space:nowrap;direction:rtl;text-align:left}
        .file .sv{color:#cf222e;font-weight:700;white-space:nowrap}
        .main{flex:1;display:flex;flex-direction:column;overflow:hidden}
        .filterbar{padding:.4rem .75rem;border-bottom:1px solid #eee;background:#fff;font-size:.82rem}
        .filterbar button{border:1px solid #ddd;background:#fff;border-radius:6px;padding:.2rem .6rem;margin-right:.35rem;cursor:pointer;font-size:.8rem}
        .filterbar button.on{background:#0969da;color:#fff;border-color:#0969da}
        .code{flex:1;overflow:auto;font-family:ui-monospace,SFMono-Regular,Menlo,Consolas,monospace;font-size:12.5px;line-height:1.5;background:#fff}
        .code table{border-collapse:collapse;width:100%}
        .code td.ln{text-align:right;color:#bbb;padding:0 .6rem;user-select:none;width:1%;white-space:nowrap;border-right:1px solid #f0f0f0}
        .code td.src{padding:0 .8rem;white-space:pre}
        .code tr.has-s td.src{background:#fff0f0}.code tr.has-k td.src{background:#f3fff5}.code tr.has-n td.src{background:#fffbe6}
        .badge{display:inline-block;min-width:1.1rem;text-align:center;border-radius:4px;font-size:10px;font-weight:700;margin-left:.5rem;padding:0 .25rem;cursor:pointer;vertical-align:middle}
        .badge.s{background:#cf222e;color:#fff}.badge.k{background:#1a7f37;color:#fff}.badge.n{background:#b88300;color:#fff}.badge.o{background:#9aa;color:#fff}
        .empty{padding:2rem;color:#999;text-align:center}
        #panel{position:fixed;right:0;top:64px;bottom:0;width:420px;max-width:90vw;background:#fff;border-left:1px solid #ddd;box-shadow:-4px 0 16px rgba(0,0,0,.08);transform:translateX(100%);transition:transform .15s;overflow:auto;z-index:10}
        #panel.open{transform:none}
        #panel .ph{padding:.8rem 1rem;border-bottom:1px solid #eee;display:flex;justify-content:space-between;align-items:center}
        #panel .ph b{font-size:.95rem}#panel .close{cursor:pointer;border:none;background:none;font-size:1.2rem;color:#888}
        #panel .body{padding:1rem}
        #panel .kv{font-size:.85rem;margin:.3rem 0}#panel .kv span{color:#888}
        #panel pre{background:#f6f8fa;border:1px solid #eee;border-radius:6px;padding:.6rem;overflow:auto;font-size:12px;white-space:pre-wrap;margin:.3rem 0}
        #panel .ins{background:#e6ffed}#panel .del{background:#ffe3e3}
        """;

    // Vanilla JS app: file list + filter + line-numbered source with clickable mutant badges + detail panel.
    private const string Js =
        """
        const ST={Survived:'s',Killed:'k',Timeout:'k',NoCoverage:'n',CompileError:'o',Ignored:'o'};
        let active=null, filter='all';
        const app=document.getElementById('app');
        app.innerHTML=`<header><h1>🔬 Mutants — ${esc(DATA.repo)}</h1>
          <div class="counts"><span class="pill s">${DATA.survived} survived</span>
          <span class="pill k">${DATA.killed} killed</span>
          <span class="pill t">${DATA.total} total mutants · ${DATA.files.length} files</span></div></header>
          <div class="layout">
            <div class="files"><div class="toolbar"><input id="q" placeholder="Filter files…"></div><div id="filelist"></div></div>
            <div class="main">
              <div class="filterbar">Show:
                <button data-f="all" class="on">all</button>
                <button data-f="s">survived</button>
                <button data-f="k">killed</button>
                <button data-f="n">no coverage</button>
              </div>
              <div class="code" id="code"><div class="empty">Select a file to view its mutants.</div></div>
            </div>
          </div>
          <div id="panel"><div class="ph"><b id="pt">Mutant</b><button class="close" onclick="closePanel()">×</button></div><div class="body" id="pb"></div></div>`;

        function esc(s){return (s||'').replace(/[&<>"]/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;'}[c]));}
        function cls(st){return ST[st]||'o';}

        function renderFiles(q){
          const list=document.getElementById('filelist');
          const files=DATA.files.filter(f=>!q||f.p.toLowerCase().includes(q.toLowerCase()));
          list.innerHTML=files.map((f)=>{
            const i=DATA.files.indexOf(f);
            return `<div class="file ${i===active?'active':''}" onclick="select(${i})">
              <span class="path">${esc(f.p)}</span><span class="sv">${f.s?f.s+'✗':''}</span></div>`;
          }).join('')||'<div class="empty">No files</div>';
        }

        function select(i){active=i;renderFiles(document.getElementById('q').value);renderCode();}

        function visible(m){
          if(filter==='all')return true;
          const c=cls(m.st);
          return (filter==='s'&&c==='s')||(filter==='k'&&c==='k')||(filter==='n'&&c==='n');
        }

        function renderCode(){
          const code=document.getElementById('code');
          if(active===null){code.innerHTML='<div class="empty">Select a file.</div>';return;}
          const f=DATA.files[active];
          const lines=f.src.split('\n');
          const byLine={};
          f.m.forEach((m,idx)=>{(byLine[m.sl]=byLine[m.sl]||[]).push({...m,idx});});
          let html='<table>';
          for(let n=1;n<=lines.length;n++){
            const ms=(byLine[n]||[]).filter(visible);
            let rowcls='';
            if(ms.some(m=>cls(m.st)==='s'))rowcls='has-s';else if(ms.some(m=>cls(m.st)==='n'))rowcls='has-n';else if(ms.some(m=>cls(m.st)==='k'))rowcls='has-k';
            const badges=ms.map(m=>`<span class="badge ${cls(m.st)}" title="${esc(m.mu)} — ${esc(m.st)}" onclick="showMutant(${m.idx})">${m.st[0]}</span>`).join('');
            html+=`<tr class="${rowcls}"><td class="ln">${n}</td><td class="src">${esc(lines[n-1])||' '}${badges}</td></tr>`;
          }
          html+='</table>';
          code.innerHTML=html;
        }

        function snippet(src,sl,sc,el,ec){
          const lines=src.split('\n');
          if(sl===el)return (lines[sl-1]||'').slice(sc-1,ec-1);
          let out=(lines[sl-1]||'').slice(sc-1);
          for(let i=sl;i<el-1;i++)out+='\n'+(lines[i]||'');
          out+='\n'+(lines[el-1]||'').slice(0,ec-1);
          return out;
        }

        function showMutant(idx){
          const f=DATA.files[active];const m=f.m[idx];
          document.getElementById('pt').textContent=m.mu;
          const orig=snippet(f.src,m.sl,m.sc,m.el,m.ec);
          document.getElementById('pb').innerHTML=
            `<div class="kv"><span>Status:</span> <b class="badge ${cls(m.st)}">${esc(m.st)}</b></div>
             <div class="kv"><span>Location:</span> ${f.p}:${m.sl}:${m.sc}</div>
             ${m.why?`<div class="kv"><span>Reason:</span> ${esc(m.why)}</div>`:''}
             <div class="kv"><span>Original:</span></div><pre class="del">${esc(orig)}</pre>
             <div class="kv"><span>Mutated to:</span></div><pre class="ins">${esc(m.r)}</pre>`;
          document.getElementById('panel').classList.add('open');
        }
        function closePanel(){document.getElementById('panel').classList.remove('open');}

        document.getElementById('q').addEventListener('input',e=>renderFiles(e.target.value));
        document.querySelectorAll('.filterbar button').forEach(b=>b.onclick=()=>{
          document.querySelectorAll('.filterbar button').forEach(x=>x.classList.remove('on'));
          b.classList.add('on');filter=b.dataset.f;renderCode();
        });
        renderFiles('');
        if(DATA.files.length)select(0);
        """;
}
