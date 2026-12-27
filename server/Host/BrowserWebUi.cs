namespace EmbyLauncher.Server.Host;

/// <summary>
/// Functional browser interface served from the server itself.
/// Uses only /api/v1 endpoints and the same credentials as the desktop/Android
/// applications. Identical source is embedded by the Android server.
/// </summary>
public static class BrowserWebUi
{
    public const string Html = @"<!doctype html>
<html lang='en'><head><meta charset='utf-8'><meta name='viewport' content='width=device-width,initial-scale=1'>
<title>Standalone Media Server</title><link rel='stylesheet' href='/web/app.css'></head>
<body><div id='app'></div><script src='/web/app.js'></script></body></html>";

    public const string Css = @"
:root{--bg:#090c0f;--surface:#141b22;--surface2:#1c262f;--border:#2b3742;--text:#eef3f6;--muted:#93a2ae;--accent:#52b54b;--error:#e06c6c}
*{box-sizing:border-box}body{margin:0;background:var(--bg);color:var(--text);font:14px/1.5 system-ui,-apple-system,Segoe UI,Roboto,sans-serif}
button,input,select{font:inherit}button{cursor:pointer;border:1px solid var(--border);background:var(--surface2);color:var(--text);border-radius:8px;padding:9px 14px}
button:hover{border-color:var(--accent)}button.primary{background:var(--accent);border-color:var(--accent);color:#071307;font-weight:600}
button.danger{color:var(--error)}input,select{width:100%;background:var(--surface);border:1px solid var(--border);color:var(--text);border-radius:8px;padding:10px 12px;margin-top:6px}
label{display:block;color:var(--muted);font-size:12px;margin-top:14px}
header{display:flex;align-items:center;gap:14px;flex-wrap:wrap;padding:14px 24px;background:var(--surface);border-bottom:1px solid var(--border)}
header h1{font-size:17px;margin:0;flex:1}header .badge{font-size:11px;color:var(--accent);border:1px solid var(--accent);padding:2px 8px;border-radius:12px}
main{padding:24px;max-width:1280px;margin:0 auto}
.card{background:var(--surface);border:1px solid var(--border);border-radius:12px;padding:18px}
.login{max-width:400px;margin:10vh auto}.login h2{margin:0 0 8px}.err{color:var(--error);margin-top:12px}
.grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(190px,1fr));gap:16px;margin-top:18px}
.tile{background:var(--surface);border:1px solid var(--border);border-radius:10px;overflow:hidden;cursor:pointer;text-align:left;padding:0;color:var(--text)}
.tile:hover{border-color:var(--accent)}.tile img{width:100%;aspect-ratio:16/9;object-fit:cover;background:var(--surface2);display:block}
.tile .caption{padding:10px 12px}.tile .title{font-weight:600;overflow:hidden;text-overflow:ellipsis;white-space:nowrap}.tile .sub{color:var(--muted);font-size:12px}
.row{display:flex;gap:10px;flex-wrap:wrap;align-items:center;margin-bottom:18px}
.pill{display:inline-block;background:var(--surface2);border:1px solid var(--border);border-radius:16px;padding:3px 10px;font-size:12px;color:var(--muted)}
.meta{display:grid;grid-template-columns:repeat(auto-fill,minmax(220px,1fr));gap:8px 18px;margin-top:12px}
.meta div{color:var(--muted)}.meta b{color:var(--text);font-weight:500}
video{width:100%;max-height:70vh;background:#000;border-radius:10px;margin-top:16px}
h2,h3{margin:0 0 8px}.muted{color:var(--muted)}.hidden{display:none}
";

    public const string Js = """
const KEY='standalone_server_token';
const app=document.getElementById('app');
let token=sessionStorage.getItem(KEY)||'';
let libraryId=null;
const esc=s=>String(s??'').replace(/&/g,'&amp;').replace(/</g,'&lt;').replace(/>/g,'&gt;').replace(/"/g,'&quot;').replace(/'/g,'&#39;');
async function api(path,opts={}){
  const headers=Object.assign({},opts.headers||{});
  if(token)headers['Authorization']='Bearer '+token;
  if(opts.body)headers['Content-Type']='application/json';
  const r=await fetch(path,Object.assign({},opts,{headers}));
  if(r.status===401){token='';sessionStorage.removeItem(KEY);renderLogin('Session expired. Sign in again.');throw new Error('Unauthorized');}
  const ct=r.headers.get('content-type')||'';
  const data=ct.includes('json')?await r.json():await r.text();
  if(!r.ok)throw new Error((data&&data.message)||('HTTP '+r.status));
  return data;
}
function mediaUrl(path){return path+(path.includes('?')?'&':'?')+'token='+encodeURIComponent(token);}
function logout(){api('/api/v1/auth/logout',{method:'POST'}).catch(()=>{});token='';sessionStorage.removeItem(KEY);libraryId=null;renderLogin('');}
function header(info,user){
  return '<header><h1>'+esc(info.serverName)+' <span class=badge>'+esc(info.platform)+' · v'+esc(info.apiVersion)+'</span></h1>'+
    '<span class=muted>'+esc(user.username)+'</span><button onclick=browseLibraries()>Libraries</button>'+
    '<button class=danger onclick=logout()>Log out</button></header>';
}
function renderLogin(err){
  app.innerHTML='<main><div class=card login><h2>Sign in</h2><p class=muted>Enter the credentials created for this server.</p>'+
    '<label>Username</label><input id=u autocomplete=username>'+
    '<label>Password</label><input id=p type=password autocomplete=current-password>'+
    '<div class=err>'+esc(err)+'</div><p><button class=primary id=go style="margin-top:16px;width:100%">Sign in</button></p></div></main>';
  const submit=async()=>{
    try{
      const r=await api('/api/v1/auth/login',{method:'POST',body:JSON.stringify({username:document.getElementById('u').value,password:document.getElementById('p').value})});
      token=r.token;sessionStorage.setItem(KEY,token);await browseLibraries();
    }catch(e){renderLogin(e.message);}
  };
  document.getElementById('go').onclick=submit;
  document.getElementById('p').onkeydown=e=>{if(e.key==='Enter')submit();};
}
async function browseLibraries(){
  try{
    const [info,user,libs]=await Promise.all([api('/api/v1/system/info'),api('/api/v1/auth/me'),api('/api/v1/libraries')]);
    libraryId=null;
    let html=header(info,user)+'<main><h2>Libraries</h2><p class=muted>'+esc(info.serverId)+' · '+esc(info.lanAddresses.join(', '))+'</p>';
    html+='<div class=grid>'+libs.libraries.map(l=>
      `<button class=tile onclick="openLibrary('${esc(l.id)}','${esc(l.name)}')"><div class=caption><div class=title>${esc(l.name)}</div><div class=sub>${esc(l.type)} · ${l.folderIds.length} folder(s)</div></div></button>`).join('')+'</div></main>';
    app.innerHTML=html;
    if(libs.libraries.length===0)app.querySelector('main').innerHTML+='<p class=muted>No libraries yet. Create libraries and scan folders from the Windows or Android application.</p>';
  }catch(e){if(token)app.innerHTML='<main><div class=card>Server unavailable: '+esc(e.message)+'<p><button onclick=browseLibraries()>Try again</button></p></div></main>';}
}
async function openLibrary(id,name){
  try{
    libraryId=id;
    const [info,user,data]=await Promise.all([api('/api/v1/system/info'),api('/api/v1/auth/me'),api('/api/v1/libraries/'+encodeURIComponent(id)+'/items')]);
    let html=header(info,user)+'<main><div class=row><button onclick=browseLibraries()>← Libraries</button><h2>'+esc(name)+'</h2>'+
      `<span class=pill>${data.totalCount} items</span><button onclick="generateLibraryArtwork('${esc(id)}')">Generate artwork</button></div>`;
    html+='<div class=grid>'+data.items.map(item=>{
      const art=item.artworkLandscape?`<img src="${esc(mediaUrl('/api/v1/items/'+item.id+'/artwork?variant=landscape'))}">`:'';
      return `<button class=tile onclick="openItem('${esc(item.id)}')">${art}<div class=caption><div class=title>${esc(item.title)}</div><div class=sub>${esc(item.mediaType)} · ${fmtSize(item.fileSize)}</div></div></button>`;
    }).join('')+'</div></main>';
    app.innerHTML=html;
  }catch(e){app.innerHTML='<main><div class=card>'+esc(e.message)+'</div></main>';}
}
async function openItem(id){
  try{
    const [info,user,item]=await Promise.all([api('/api/v1/system/info'),api('/api/v1/auth/me'),api('/api/v1/items/'+encodeURIComponent(id))]);
    const art=item.artworkLandscape?esc(mediaUrl('/api/v1/items/'+item.id+'/artwork?variant=landscape')):'';
    const rows=[['Original file',item.originalFileName],['Size',fmtSize(item.fileSize)],['Duration',item.durationSeconds!=null?item.durationSeconds.toFixed(1)+' s':''],
      ['Resolution',item.width&&item.height?item.width+'×'+item.height:''],['Frame rate',item.frameRate],['Video codec',item.videoCodec],
      ['Audio codec',item.audioCodec],['Bitrate',item.bitrate],['Series',item.seriesName],['Season',item.seasonNumber],
      ['Episode',item.episodeNumber],['Artist',item.artist],['Album',item.album],['Track',item.trackNumber],
      ['Modified',item.dateModified],['Metadata provider',item.metadataProvider],['Artwork position',item.artworkSourcePositionSeconds!=null?item.artworkSourcePositionSeconds.toFixed(1)+' s':''],
      ['Audio tracks',item.audioTracks?item.audioTracks.length:0],['Subtitle tracks',item.subtitleTracks?item.subtitleTracks.length:0]]
      .filter(r=>r[1]!==null&&r[1]!==undefined&&r[1]!=='').map(r=>'<div>'+esc(r[0])+': <b>'+esc(r[1])+'</b></div>').join('');
    let html=header(info,user)+`<main><div class=row><button onclick="openLibrary('${esc(item.libraryId)}','Library')">← Library</button>`+
      `<h2>${esc(item.title)}</h2><button onclick="generateItemArtwork('${esc(item.id)}')">Generate artwork</button></div>`;
    if(art)html+='<img src="'+art+'">';
    if(item.mediaType==='video')html+='<video controls preload=metadata src="'+esc(mediaUrl('/api/v1/items/'+item.id+'/stream'))+'"></video>';
    else html+='<audio controls src="'+esc(mediaUrl('/api/v1/items/'+item.id+'/stream'))+'"></audio>';
    html+='<div class=meta>'+rows+'</div></main>';
    app.innerHTML=html;
  }catch(e){app.innerHTML='<main><div class=card>'+esc(e.message)+'</div></main>';}
}
async function generateItemArtwork(id){
  try{await api('/api/v1/items/'+encodeURIComponent(id)+'/artwork',{method:'POST',body:'{}'});openItem(id);}
  catch(e){alert('Artwork generation failed: '+e.message);}
}
async function generateLibraryArtwork(id){
  try{await api('/api/v1/libraries/'+encodeURIComponent(id)+'/artwork',{method:'POST',body:'{}'});alert('Artwork generation started.');}
  catch(e){alert('Artwork generation failed: '+e.message);}
}
function fmtSize(n){if(n==null)return '';return (n/1048576).toFixed(1)+' MB';}
(async()=>{if(!token){renderLogin('');return;}try{await browseLibraries();}catch(e){renderLogin('');}})();
""";
}
