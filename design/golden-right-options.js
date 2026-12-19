/* Shared design preview for both URLs. Authorization and installation are simulated. */
(function () {
  'use strict';
  const UI = DeniceUI, D = DeniceDiagnostics, { h } = UI;
  const providers = [{ id:'claude', name:'Claude', maker:'Anthropic', logo:'setup-proposal-assets/claude.svg' }, { id:'codex', name:'Codex', maker:'OpenAI', logo:'setup-proposal-assets/openai.svg' }];
  const host = document.getElementById('preview');
  const shell = UI.LayoutShell.mount(host, { mode:'goldenRight', width:host.clientWidth, height:host.clientHeight, speech:false, display:{content:'empty'} });
  const menu = UI.SubmenuDisplay(), display = shell.parts.display;
  const diagnostics = D.CardsView({density:'golden', heads:[D.osHead(D.OS.macos),D.cpuHead(D.CPU.macos)]});
  let active='settings', base='none', step='list', selected=null, connected=[], google=false, away=false, timer=null, expired=[], paused=false, disconnecting=null;
  const settings = UI.IconButton({label:'Settings', icon:'<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M4 7h16M4 17h16"/><circle cx="9" cy="7" r="3"/><circle cx="15" cy="17" r="3"/></svg>', onClick:()=>toggle('settings')});
  settings.el.classList.add('gr-setup-control');shell.el.querySelector('[data-region="controls"]').prepend(settings.el);
  const edge = DeniceProposed.EdgeTab({onClick:()=>{away=false;draw();display.parts.hide.el.focus();}});shell.el.append(edge.el);
  shell.set({onDiagnostics:()=>toggle('diagnostics')});
  const action=(label,fn)=>h('button',{type:'button',class:'gr-action',text:label,onclick:fn});
  function stop(){disconnecting=null;clearTimeout(timer);timer=null;away=false;}
  function close(){const opener=active==='diagnostics'?shell.parts.diagnostics.el:settings.el;stop();active='';step='list';draw();opener.focus();}
  function toggle(which){if(active===which)close();else{stop();active=which;step='list';draw();}}
  function choose(){stop();active='settings';step='choose';draw();menu.body.querySelector('.gr-provider')?.focus();}
  function cancel(){stop();active='settings';step=expired.includes(selected?.id)?'list':'choose';draw();menu.body.querySelector('[data-provider="'+selected?.id+'"]')?.focus();}
  const pending = ['checking','installing','opening'];
  function schedule(){if(!paused && pending.includes(step))timer=setTimeout(advance,800);}
  function advance(){stop();if(step==='checking')step=document.getElementById('missing').checked?'missing':'opening';else if(step==='installing')step='opening';else if(step==='opening'){active='browser';step='login';}draw();schedule();}
  function connect(provider){stop();paused=false;selected=provider;google=false;active='settings';step='checking';draw();schedule();}
  function install(){stop();step='installing';draw();schedule();}
  function complete(){if(active!=='browser'||!google)return;connected=[...new Set([...connected,selected.id])];expired=expired.filter(id=>id!==selected.id);stop();active='settings';step='list';draw();menu.body.focus();}
  function fail(){if(!pending.includes(step)&&active!=='browser')return;stop();active='settings';step=step==='checking'?'check-failed':step==='installing'?'install-failed':'failed';draw();menu.body.querySelector('.gr-action')?.focus();}
  function card(provider,lines){return D.HeadCard({density:'golden',head:{logo:{src:provider.logo,caption:provider.name},title:provider.name,line2:[lines[0]],line3:[lines[1]]}}).el;}
  function accountCard(provider){
    const id=provider.id;
    const el=card(provider,['denice@nuevco.com',expired.includes(id)?'Login expired':'Signed in']);
    el.classList.add('gr-account');
    const details=el.querySelector('.dn-dg-head-text');
    const [name,account,status]=details.children;
    status.classList.add('gr-account-status');
    status.dataset.attention=String(expired.includes(id));
    details.replaceChildren(h('div',{class:'gr-account-heading'},[name,status]),account);
    const actions=h('div',{class:'gr-account-actions'});
    if(disconnecting===id){
      status.textContent='Disconnect?';status.dataset.attention='true';
      actions.append(action('Cancel',()=>{disconnecting=null;draw();}),action('Disconnect',()=>{connected=connected.filter(value=>value!==id);expired=expired.filter(value=>value!==id);disconnecting=null;draw();}));
    }else{
      if(expired.includes(id))actions.append(action('Reconnect',()=>connect(provider)));
      actions.append(action('Disconnect',()=>{disconnecting=id;draw();}));
    }
    el.append(actions);
    return el;
  }
  function content(){
    const el=h('div',{class:'gr-content'});
    if(step==='choose'){
      providers.filter(p=>!connected.includes(p.id)).forEach(p=>el.append(h('button',{type:'button',class:'gr-provider','data-provider':p.id,'aria-label':'Log in to '+p.name,onclick:()=>connect(p)},[card(p,[p.maker,'Log in →'])])));
    }else if(pending.includes(step))el.append(h('div',{class:'gr-empty',role:'status','aria-live':'polite'},[h('img',{class:'gr-stage-logo',src:selected.logo,alt:selected.name}),h('span',{class:'gr-spinner','aria-hidden':'true'}),h('h2',{text:({checking:'Checking ',installing:'Installing ',opening:'Opening login for '})[step]+selected.name}),action('Cancel',cancel)]));
    else if(step==='missing')el.append(h('div',{class:'gr-empty'},[h('img',{class:'gr-stage-logo',src:selected.logo,alt:selected.name}),h('h2',{text:selected.name+' software is missing'}),action('Install '+selected.name,install),action('Cancel',cancel)]));
    else if(step==='failed'||step==='install-failed'||step==='check-failed')el.append(h('div',{class:'gr-empty',role:'alert'},[h('img',{class:'gr-stage-logo',src:selected.logo,alt:selected.name}),h('h2',{text:step==='check-failed'?'Software check did not finish':step==='install-failed'?'Installation did not finish':'Login did not finish'}),action('Try again',()=>step==='install-failed'?install():connect(selected)),action('Back to brains',()=>{stop();step='list';draw();})]));
    else{
      el.append(h('nav',{'aria-label':'Settings sections'},[h('button',{type:'button',text:'Brains','aria-current':'page',onclick:()=>{step='list';draw();}})]));
      if(connected.length){connected.forEach(id=>el.append(accountCard(providers.find(p=>p.id===id))));if(connected.length<providers.length)el.append(action('Add Brain',choose));}
      else el.append(h('div',{class:'gr-empty'},[h('h2',{text:'Add your first brain'}),action('Add Brain',choose)]));
    }return el;
  }
  function draw(resize=false){
    const browser=active==='browser';
    document.getElementById('accounts').value=connected.length===2?'both':connected[0]||'none';
    if(selected)document.getElementById('provider').value=selected.id;
    document.getElementById('state').value=!active?'closed':browser?(google?'google':'login'):step==='list'&&expired.length?'expired':step;

    shell.set({mode:browser?'goldenLeft':active?'goldenRight':base==='content'?'goldenLeft':'none',displayOpen:!away,...(resize?{width:host.clientWidth,height:host.clientHeight}:{}),display:{content:browser?'browser':'empty',url:browser?'https://login-preview.invalid/'+selected.id+(google?'/google':''):'',canGoBack:browser,canGoForward:false,onBack:cancel,onReload:()=>{google=false;draw();},onMoveAway:()=>{away=true;draw();edge.el.focus();}}});
    settings.set({pressed:active==='settings'||browser});shell.parts.diagnostics.set({pressed:active==='diagnostics'});edge.set({shown:browser&&away});
    document.getElementById('finish').disabled=!browser||!google;document.getElementById('fail').disabled=!browser&&!pending.includes(step);document.getElementById('advance').disabled=!pending.includes(step);
    display.address.input.readOnly=true;
    if(browser){
      display.view.querySelector('.gr-login')?.remove();
      display.view.append(h('section',{class:'gr-login','aria-label':selected.name+' login'},[h('img',{src:selected.logo,alt:selected.name}),h('span',{class:'gr-simulation',text:'Simulated authorization'}),h('h1',{text:google?'Authorize '+selected.name:'Sign in to '+selected.name}),...(google?[h('p',{text:'Use this sample Google account to finish the preview. No account or credentials are sent.'})]:[]),...(google?[h('div',{class:'gr-mock-account'},[h('strong',{text:'Sample Google account'}),h('span',{text:'denice@nuevco.com'})]),action('Authorize '+selected.name+' · simulation',complete)]:[action('Continue with Google',()=>{google=true;draw();display.view.querySelector('.gr-action')?.focus();})]),action('Cancel',cancel)]));return;
    }
    if(active){menu.set({backLabel:'Back to brains',name:active==='diagnostics'?'Diagnostics':'Settings',child:active==='settings'&&step!=='list'?'Add Brain':'',onBack:active==='settings'&&step!=='list'?()=>{stop();step='list';draw();menu.body.querySelector('.gr-action')?.focus();}:null,onClose:close,content:active==='diagnostics'?diagnostics.el:content()});display.empty.replaceChildren(menu.el);}
    else display.empty.replaceChildren(h('section',{class:'gr-main-content'},[h('h2',{text:'Main content'}),h('p',{text:'Preview starting point · Golden Left'}),h('p',{text:'Open Settings or Diagnostics. Closing the menu returns here.'})]));
  }
  document.getElementById('base').addEventListener('change',e=>{stop();base=e.target.value;active='';step='list';draw();});
  document.getElementById('finish').addEventListener('click',complete);
  document.getElementById('fail').addEventListener('click',fail);
  document.getElementById('advance').addEventListener('click',advance);
  function previewState(){
    stop();paused=true;expired=[];google=false;
    const accounts=document.getElementById('accounts').value;
    connected=accounts==='both'?providers.map(p=>p.id):accounts==='none'?[]:[accounts];
    selected=providers.find(p=>p.id===document.getElementById('provider').value);
    step=document.getElementById('state').value;active='settings';
    if(step==='closed'){active='';step='list';}
    else if(step==='login'||step==='google'){active='browser';google=step==='google';step='login';}
    else if(step==='success'){connected=[...new Set([...connected,selected.id])];step='list';}
    else if(step==='cancelled'){step='choose';}
    else if(step==='expired'){connected=[...new Set([...connected,selected.id])];expired=[selected.id];step='list';}
    draw();
  }
  for(const id of ['accounts','provider','state'])document.getElementById(id).addEventListener('change',previewState);
  document.getElementById('reset').addEventListener('click',()=>{document.getElementById('accounts').value='none';document.getElementById('state').value='list';previewState();});
  document.addEventListener('keydown',e=>{if(e.key==='Escape'&&active){e.preventDefault();active==='browser'?cancel():close();}});
  new ResizeObserver(()=>draw(true)).observe(host);draw();
})();
