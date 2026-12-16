import {h, $, icon, button, input, field, dialog, select, friendly, request, download} from './common.js'
import {connectionText, formats, profile} from './formats.js'
import './connection.css'

export function connectionButton(db,compact=false){
  const btn=button('', 'Link2', ()=>openConnection(db),compact?'connect-small quiet':'connect-open','Tilslut lokalt til '+friendly(db))
  btn.append(h('span','',compact?'Tilslut':'Tilslut lokalt'))
  return btn
}

function openConnection(db){
  const {system,ca:filename}=profile(db)
  const screen=$('dialog')
  const lifetime=new AbortController()
  const main=h('section','connector')
  const live=()=>screen.open&&main.isConnected&&!lifetime.signal.aborted
  const format=select(Object.entries(formats).map(([id,[label]])=>[id,label]),'npgsql','Format')
  const tls=h('span','badge')
  const help=h('p','muted')
  const code=h('pre',{class:'snippet',tabindex:'0','aria-label':'Forbindelsesstreng'})
  const status=h('div',{class:'connection-status',role:'status'})
  const info=h('div',{class:'connect-info',role:'status'})
  const username=input('Dit PostgreSQL-brugernavn','',{autocapitalize:'none',spellcheck:'false'})
  const password=input('Din PostgreSQL-kode','',{type:'password',autocomplete:'off',spellcheck:'false'})
  const userLabel=h('code')
  const passLabel=h('code')
  const alternate=h('input',{type:'checkbox',autocomplete:'off'})
  const useCA=()=>!system&&alternate.checked
  const requireOnly=()=>system&&alternate.checked
  const ca=input('Sti til CA-certifikat',filename,{spellcheck:'false'})
  const mask='••••••••'
  // Automatic credentials live only in this dialog closure. In particular,
  // never populate a masked input with the actual downloaded password.
  let login=null,expiryTimer,expires=0,reveal=false,manual=false
  const user=()=>manual?username.value.trim():login?.username||''
  const pass=()=>manual?password.value:login?.password||''
  const inform=(message,error=false)=>{
    status.textContent=message
    status.classList.toggle('error',error)
  }
  async function copy(value,success){
    if(!value||!live())return
    try{
      await navigator.clipboard.writeText(value)
      if(live())inform(success)
    }catch{if(live())inform('Browseren blokerede kopiering. Vis koden, og kopiér teksten manuelt.',true)}
  }
  function text(secret){
    return connectionText(format.value,db,{user:user(),password:secret,ca:useCA()?ca.value:'',requireOnly:requireOnly(),canEdit:login?.canEdit})
  }
  const show=button('Vis kode','Eye',()=>{if(current()){reveal=!reveal;paint()}},'quiet')
  const copyUser=button('','Copy',()=>current()&&copy(user(),'Brugernavnet er kopieret.'),'quiet','Kopiér brugernavn')
  const copyPassword=button('','Copy',()=>current()&&copy(pass(),'Koden er kopieret. Del den ikke med andre.'),'quiet','Kopiér adgangskode')
  const credentials=h('div','connect-logins',
    h('div','connect-login',h('div','',h('small','muted','Brugernavn'),userLabel,username),copyUser),
    h('div','connect-login',h('div','',h('small','muted','Adgangskode'),passLabel,password),copyPassword))
  credentials.hidden=true
  const retry=button('Prøv igen','RotateCw',loadLogin)
  const fallback=button('Indtast selv','Pencil',()=>{
    manual=true
    info.replaceChildren(h('span','muted','Brug dit eget PostgreSQL-login.'),retry)
    paint()
    username.focus()
  },'quiet')
  const copyBtn=button('Kopiér med kode','Copy',()=>{
    if(!current())return
    const terminal=format.value==='psql'
    return copy(text(terminal?'':pass()),terminal?'Kommandoen er kopieret. Indtast koden i terminalen.':
      'Kopieret med kode. Del ikke teksten, og hold den ude af Git.')
  },'primary')
  const saveBtn=button('Hent skabelon','Download',()=>{
    const ext=formats[format.value][2]
    download(new Blob([text('')+'\n'],{type:'text/plain;charset=utf-8'}),db.database+'-'+format.value+'.'+ext)
    inform('Skabelonen er hentet uden adgangskode.')
  },'','Hent skabelon uden adgangskode')
  const caButton=button('Hent CA-certifikat','Download',async()=>{
    caButton.disabled=true
    try{
      const res=await request(db,'ca',{},lifetime.signal)
      if(!(res instanceof Response))throw Error()
      const pem=await res.text()
      const base64=pem.replace(/-----[^-]+-----|\s/g,'')
      const der=Uint8Array.from(atob(base64),c=>c.charCodeAt(0))
      const digest=new Uint8Array(await crypto.subtle.digest('SHA-256',der))
      if(!live())return
      download(new Blob([pem],{type:'application/x-pem-file'}),filename)
      inform('CA hentet. SHA-256 '+Array.from(digest,b=>b.toString(16).padStart(2,'0')).join(':').toUpperCase())
    }catch{if(live())inform('Kunne ikke hente CA-certifikatet.',true)}
    finally{caButton.disabled=false}
  })
  const caOptions=h('div','stack ca-settings',h('div','actions',field('Sti til CA-certifikatet',ca),caButton),
    h('p','muted','Læg certifikatet i programmets arbejdsmappe, eller indsæt den fulde sti på din computer.'))
  const tlsNote=h('p','muted')
  const advanced=h('details','connect-advanced',h('summary','',icon('ChevronRight',16),'Avanceret TLS'),
    h('label','check',alternate,system?'Brug require uden certifikatkontrol':'Brug CA-certifikat og verify-full'),
    system?h('p','muted','Vælg kun require, hvis din klient ikke kan bruge systemets CA-lager, fx med ældre libpq på Windows.'):caOptions)

  function clear(){
    clearTimeout(expiryTimer)
    login=null
    expires=0
    manual=reveal=false
    password.value=username.value=''
    password.type='password'
    code.textContent=passLabel.textContent=userLabel.textContent=''
    inform('')
  }
  function unavailable(message){
    clear()
    info.replaceChildren(h('span','warning',message),h('div','actions',retry,fallback))
    paint()
  }
  function current(){
    if(!live())return false
    if(expires&&expires<=Date.now()){
      unavailable('Dit lokale login er udløbet. Hent et nyt login.')
      return false
    }
    return true
  }
  function watchExpiry(){
    if(current()&&expires)expiryTimer=setTimeout(watchExpiry,Math.min(expires-Date.now(),2147483647))
  }
  async function loadLogin(){
    clear()
    info.replaceChildren(h('span','muted','Henter dit personlige login…'))
    paint()
    try{
      const data=await request(db,'local-login',{},lifetime.signal)
      if(!live())return
      if(typeof data?.username!=='string'||!data.username.trim()||typeof data.password!=='string'||!data.password)throw Error()
      if(data.expiresAt!=null){
        expires=Date.parse(data.expiresAt)
        if(!Number.isFinite(expires)||expires<=Date.now())throw Error()
      }
      login={username:data.username,password:data.password,canEdit:data.canEdit}
      info.replaceChildren()
      if(expires){
        info.append(h('small','muted','Lokalt login udløber '+new Date(expires).toLocaleString('da-DK',{dateStyle:'short',timeStyle:'short'})))
        watchExpiry()
      }
      paint()
    }catch(e){
      if(live())unavailable(e.status===403?'Dit login har ikke direkte adgang til denne database.':'Kunne ikke hente dit lokale login.')
    }
  }
  function paint(){
    const f=format.value
    const terminal=f==='psql'
    const hasPassword=!!pass()
    const missingCA=useCA()&&!ca.value.trim()
    const verify=system?!requireOnly():useCA()
    const masked=hasPassword?(reveal?pass():mask):''
    credentials.hidden=!manual&&!login
    username.hidden=password.hidden=!manual
    userLabel.hidden=passLabel.hidden=manual
    userLabel.textContent=manual?'':user()
    passLabel.textContent=manual?'':masked
    password.type=reveal?'text':'password'
    show.hidden=!hasPassword
    const label=reveal?'Skjul kode':'Vis kode'
    show.replaceChildren(icon('Eye'),label)
    show.setAttribute('aria-label',label)
    show.setAttribute('aria-pressed',String(reveal))
    show.title=label
    copyUser.disabled=!user()
    copyPassword.disabled=!hasPassword
    caOptions.hidden=!useCA()
    tls.replaceChildren(icon(verify?'ShieldCheck':'LockKeyhole',14),verify?'TLS · verify-full':'TLS · require')
    tlsNote.hidden=verify
    tlsNote.textContent='TLS krypterer forbindelsen. '+(system?'Slå require fra for også at bekræfte serverens identitet.':'Vælg et CA-certifikat under Avanceret TLS for også at bekræfte serverens identitet.')
    code.textContent=missingCA?'Angiv stien til dit CA-certifikat.':text(terminal?'':masked)
    if(!reveal&&hasPassword)code.textContent=code.textContent.replace(encodeURIComponent(mask),mask)
    help.textContent=formats[f][1]+(system&&!requireOnly()&&['psql','env','uri','python'].includes(f)?' Brug libpq 16 eller nyere.':'')
    copyBtn.disabled=missingCA||!user()||(!terminal&&!hasPassword)
    saveBtn.disabled=missingCA
    const action=terminal?'Kopiér kommando':'Kopiér med kode'
    copyBtn.replaceChildren(icon('Copy'),action)
    copyBtn.setAttribute('aria-label',action)
    copyBtn.title=action
  }
  const fields=h('div','connect-fields')
  for(const [label,value] of [['Vært',db.host],['Port',String(db.port)],['Database',db.database]]){
    const row=button('','Copy',()=>copy(value,label+' kopieret.'),'quiet','Kopiér '+label.toLowerCase())
    row.prepend(h('div','',h('small','muted',label),h('code','',value)))
    fields.append(row)
  }
  main.append(h('div','line',h('strong','',friendly(db)),tls),fields,credentials,info)
  if(db.id==='demo')main.append(h('small','muted','Demo kræver også, at din IP-adresse er godkendt.'))
  main.append(field('Format',format),code,help,advanced,tlsNote,status)
  format.onchange=alternate.onchange=()=>{reveal=false;inform('');paint()}
  for(const item of [username,ca,password])item.oninput=()=>{inform('');paint()}
  const {form}=dialog('Tilslut lokalt',main)
  form.autocomplete='off'
  form.querySelector('footer').replaceChildren(h('div','actions connect-buttons',show,saveBtn,copyBtn))
  format.focus({preventScroll:true})
  function dispose(){
    lifetime.abort()
    clear()
    main.replaceChildren()
    form.remove()
  }
  screen.addEventListener('close',dispose,{once:true,signal:lifetime.signal})
  window.addEventListener('pagehide',()=>{
    if(live())screen.close()
    dispose()
  },{once:true,signal:lifetime.signal})
  document.addEventListener('visibilitychange',()=>{
    if(document.hidden&&reveal){reveal=false;paint()}
    if(!document.hidden)current()
  },{signal:lifetime.signal})
  loadLogin()
}
