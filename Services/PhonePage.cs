namespace TodoApp.Services;

internal static class PhonePage
{
    internal static string Create(bool download, string nonce) =>
        Html.Replace("@@nonce@@", nonce).Replace("@@download@@", download ? "true" : "false");

    const string Html = """
<!doctype html>
<html lang="zh"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1">
<title>JeffBox</title>
<style nonce="@@nonce@@">
:root{color-scheme:light dark;--bg:#f2f5fa;--paper:#fff;--fg:#122035;--dim:#4a5a72;--line:#dbe2ef;--primary:#185ea7;--on:#fff}
@media(prefers-color-scheme:dark){:root{--bg:#131720;--paper:#202631;--fg:#eff4ff;--dim:#b5c2d7;--line:#394356;--primary:#86bdff;--on:#11223b}}
*{box-sizing:border-box}body{background:var(--bg);color:var(--fg);font:16px/1.55 system-ui;margin:0;padding:20px}
main{max-width:480px;margin:6vh auto}header{display:flex;gap:9px;align-items:center;font-size:18px;font-weight:650}
header b{background:var(--primary);color:var(--on);border-radius:7px;width:27px;text-align:center}
section{padding:20px;background:var(--paper);border:1px solid var(--line);border-radius:16px;margin:18px 0}
h1{font-size:23px;margin:0 0 16px}input,textarea,button{font:inherit;width:100%;background:var(--bg);color:var(--fg);border-radius:8px;padding:11px;border:1px solid var(--line);margin:6px 0 14px}
#code{letter-spacing:.25em;font-weight:600}button{background:var(--primary);color:var(--on);font-weight:650;margin-bottom:0}
button:disabled{opacity:.65}p,small{color:var(--dim);font-size:14px;overflow-wrap:anywhere}p{margin-bottom:0}
</style></head><body><main>
<header><b>✓</b>JeffBox</header>
<section><h1 id="heading"></h1>
<label><span id="label"></span><input id="code" type="text" inputmode="numeric" autocomplete="off" maxlength="8"></label>
<div id="source" hidden><input type="file" id="file"><textarea rows="3" id="text" maxlength="64000"></textarea></div>
<button id="go" type="button"></button><p id="status" role="status"></p></section><small id="hint"></small>
<script nonce="@@nonce@@">
const down=@@download@@,zh=navigator.language.toLowerCase().startsWith('zh'),tr=(a,b)=>zh?a:b;
document.documentElement.lang=zh?'zh':'en';
const el=id=>document.getElementById(id);
el('heading').textContent=down?tr('从电脑接收','Receive from computer'):tr('发送到电脑','Send to computer');
el('label').textContent=tr('电脑上的 8 位配对码','8-digit code on the computer');
el('source').hidden=down;
el('text').placeholder=tr('或在这里输入文字','Or type a message here');
el('file').onchange=()=>el('text').disabled=el('file').files.length>0;
el('go').textContent=down?tr('申请下载','Request download'):tr('申请发送','Request transfer');
el('hint').textContent=tr('可信局域网专用 · HTTP 明文 · 单次 128 MiB 上限。请勿传输敏感资料。','Trusted LAN only. Unencrypted HTTP. Up to 128 MiB. Avoid sensitive content.');
const say=t=>el('status').textContent=t;
el('go').onclick=async()=>{
 const code=el('code').value.trim(),file=el('file').files[0];
 if(!/^[0-9]{8}$/.test(code))return say(tr('请填写配对码。','Check the pairing code.'));
 const body=down?'':file||new Blob([el('text').value],{type:'text/plain'});
 if(!down&&(!body.size||body.size>134217728))return say(tr('请选择非空文件或文字，最大 128 MiB。','Choose a nonempty file or message up to 128 MiB.'));
 el('go').disabled=true;
 say(tr('请在电脑端核对并确认。','Confirm the request on your computer.'));
 try{
   let resp=await fetch(down?'/get':'/prepare',{method:'POST',credentials:'omit',headers:{'X-JeffBox-Code':code,'X-JeffBox-Size':down?'0':String(body.size),'X-JeffBox-Name':encodeURIComponent(file?file.name:'message.txt')},body:''});
   if(!down && resp.ok){
     const token=await resp.text();
     say(tr('已获允许，正在传输…','Approved. Transferring…'));
     resp=await fetch('/put',{method:'POST',credentials:'omit',headers:{'X-JeffBox-Token':token},body});
   }
   if(!resp.ok){say(tr('请求被拒绝，请核对配对码、文件类型和电脑确认。','Check the code, file type and desktop approval.'));el('go').disabled=false;return}
   if(down){
     const url=URL.createObjectURL(await resp.blob());
     const a=document.createElement('a');a.href=url;a.download=decodeURIComponent(resp.headers.get('X-JeffBox-Name'));a.textContent=tr('点此保存 ','Tap to save ')+a.download;
     say('');el('status').appendChild(a);
   } else say(tr('已保存到电脑。','Saved on the computer.'));
   el('code').value='';
 }catch(e){say(tr('连接已中断或会话到期，请在电脑端重新开启。','Connection closed. Start another session on your computer.'));el('go').disabled=false}
};
</script></main></body></html>
""";
}
