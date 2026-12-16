import {h, $, icon, button, input, field, dialog, select, friendly, request, download} from './common.js'
import {connectionText, formats, profile} from './formats.js'
import './connection.css'

export function connectionButton(db,compact=false){
  const btn=button('', 'Link2', ()=>openConnection(db),compact?'connect-small quiet':'connect-open','Tilslut lokalt til '+friendly(db))
  btn.append(h('span','',compact?'Tilslut':'Tilslut lokalt'))
  return btn
}

function openConnection(db){
  const profileDb=profile(db)
  const {lab}=profileDb
  const screen=$('dialog')
  const lifetime=new AbortController()
  const status=h('div',{class:'connection-status',role:'status'})
  const inform=(message,error=false)=>{
    status.textContent=message
    status.classList.toggle('error',error)
  }
  async function copy(value,success){
    try{
      await navigator.clipboard.writeText(value)
      inform(success)
    }catch{inform('Browseren blokerede kopiering. Markér teksten og kopiér den manuelt.',true)}
  }
  const main=h('section','connector')
  const format=select(Object.entries(formats).map(([id,[label]])=>[id,label]),'npgsql','Format')
  const username=input('Dit PostgreSQL-brugernavn',profileDb.user,{readOnly:!!profileDb.user,autocapitalize:'none',spellcheck:'false'})
  const ca=input('Sti til CA-certifikat',profileDb.ca,{spellcheck:'false'})
  const password=input('PostgreSQL-kode','',{type:'password',autocomplete:'off',spellcheck:'false'})
  const include=h('input',{type:'checkbox',autocomplete:'off'})
  const help=h('p','muted')
  const code=h('pre',{class:'snippet',tabindex:'0','aria-label':'Forbindelsesstreng'})
  const fields=h('div','connect-fields')
  const secretRow=h('div','connect-secret')
  let reveal=false
  const show=button('Vis kode','Eye',()=>{reveal=!reveal;paint()},'quiet')
  const copyBtn=button('Kopiér skabelon','Copy',copyConnection,'primary')
  const saveBtn=button('Hent skabelon','Download',()=>{
    const ext=formats[format.value][2]
    download(new Blob([text('')+'\n'],{type:'text/plain;charset=utf-8'}),db.database+'-'+format.value+'.'+ext)
    inform('Skabelonen er hentet uden adgangskode.')
  },'','Hent skabelon uden adgangskode')
  const footer=h('div','actions connect-buttons',show,saveBtn,copyBtn)
  const labButton=button('Hent mit Lab-login','KeyRound',async()=>{
    labButton.disabled=true
    inform('Kontrollerer ejerskab i Postgres Lab…')
    try{
      const data=await request(db,'lab-login',{},lifetime.signal)
      if(!screen.open||lifetime.signal.aborted||!main.isConnected||format.value==='psql')return
      if(data.username!==db.database||!data.password)throw Error('Kunne ikke bekræfte dit Lab-login.')
      include.checked=true
      password.value=data.password
      reveal=false
      paint()
      inform('Dit eget Lab-login er hentet. Koden er skjult i eksemplet.')
    }catch(e){if(!lifetime.signal.aborted)inform(e.message,true)}
    finally{labButton.disabled=false}
  })
  const caButton=button('Hent CA-certifikat','Download',async()=>{
    caButton.disabled=true
    try{
      const res=await request(db,'ca',{},lifetime.signal)
      if(!(res instanceof Response))throw Error('Kunne ikke hente CA-certifikatet.')
      const pem=await res.text()
      const base64=pem.replace(/-----[^-]+-----|\s/g,'')
      const der=Uint8Array.from(atob(base64),c=>c.charCodeAt(0))
      const digest=new Uint8Array(await crypto.subtle.digest('SHA-256',der))
      if(lifetime.signal.aborted)return
      download(new Blob([pem],{type:'application/x-pem-file'}),profileDb.ca)
      inform('CA hentet. SHA-256 '+Array.from(digest,b=>b.toString(16).padStart(2,'0')).join(':').toUpperCase())
    }catch(e){if(!lifetime.signal.aborted)inform(e.message,true)}
    finally{caButton.disabled=false}
  })
  const source=lab?h('div','line',h('p','muted','Kun ejeren kan hente sin kode fra ',
    h('a',{href:'https://postgres-lab.mercantec.tech/',target:'_blank',rel:'noopener noreferrer'},'Postgres Lab'),'.'),labButton):
    h('div','stack ca-settings',h('div','actions',field('Sti til CA-certifikatet',ca),caButton),
      h('p','muted','Læg certifikatet i programmets arbejdsmappe, eller indsæt den fulde sti på din computer.'))
  function clear(){
    reveal=false
    password.value=''
    password.type='password'
    include.checked=false
    code.textContent=''
    inform('')
  }
  function text(pass){
    return connectionText(format.value,db,{user:username.value,password:pass,ca:ca.value})
  }
  const withPassword=()=>format.value!=='psql'&&include.checked&&!!password.value
  async function copyConnection(){
    const secret=withPassword()
    const complete=secret||format.value==='psql'
    await copy(text(secret?password.value:''),secret?'Kopieret med kode. Del ikke teksten, og hold den ude af Git.':
      complete?'Kommandoen er kopieret. Skriv koden i terminalen.':'Skabelon kopieret. Udfyld felterne med DIT_ og DIN_ lokalt.')
  }
  function paint(){
    const f=format.value
    const terminal=f==='psql'
    const ready=!!username.value.trim()&&(lab||!!ca.value.trim())
    const hasPassword=withPassword()
    code.textContent=text(hasPassword?(reveal?password.value:'••••••••'):'')
    if(hasPassword&&!reveal)code.textContent=code.textContent.replace(encodeURIComponent('••••••••'),'••••••••')
    help.textContent=formats[f][1]+(lab&&['psql','env','uri','python'].includes(f)?' Brug libpq 16 eller nyere.':'')
    show.hidden=!hasPassword
    password.type=reveal?'text':'password'
    show.textContent=reveal?'Skjul kode':'Vis kode'
    show.setAttribute('aria-label',show.textContent)
    show.title=show.textContent
    labButton.hidden=terminal
    toggle.hidden=terminal
    secretRow.hidden=!include.checked||terminal
    copyBtn.disabled=(!lab&&!ca.value.trim())||(include.checked&&!terminal&&(!hasPassword||!ready))
    saveBtn.disabled=!lab&&!ca.value.trim()
    const action=hasPassword?'Kopiér med kode':terminal&&ready?'Kopiér kommando':'Kopiér skabelon'
    copyBtn.replaceChildren(icon('Copy'),action)
    copyBtn.setAttribute('aria-label',action)
    copyBtn.title=action
  }
  const toggle=h('label','check',include,'Medtag min PostgreSQL-kode')
  secretRow.append(field('PostgreSQL-kode',password),h('small','muted','Brug din databasekode. Del aldrig din kode eller en fil med kode i Git.'))
  for(const [label,value] of [['Vært',db.host],['Port',String(db.port)],['Database',db.database]]){
    const row=button('','Copy',()=>copy(value,label+' kopieret.'),'quiet','Kopiér '+label.toLowerCase())
    row.prepend(h('div','',h('small','muted',label),h('code','',value)))
    fields.append(row)
  }
  const note=lab?'Dit direkte Lab-login kan ændre data i din egen booking.':db.id==='demo'?
    'Demo tillader kun én godkendt IP-adresse. Direkte login kræver en særskilt kode og kan ændre data.':
    'Brug dit personlige dev_-login til '+(db.id==='dev'?'DEV':'PROD')+'. Adgang i Data Studio giver ikke automatisk et lokalt login.'
  main.append(h('div','line',h('strong','',friendly(db)),h('span','badge',icon('ShieldCheck',14),'TLS · verify-full')),
    fields,h('p','muted',note),h('div','connect-options',field('Format',format),field('Brugernavn',username)),source,toggle,secretRow,
    code,help,status)
  format.onchange=()=>{if(format.value==='psql')clear();reveal=false;inform('');paint()}
  for(const item of [username,ca,password])item.oninput=()=>{inform('');paint()}
  include.onchange=()=>{if(!include.checked)clear();paint();if(include.checked)password.focus()}
  const {form}=dialog('Tilslut lokalt',main)
  form.autocomplete='off'
  form.querySelector('footer').replaceChildren(footer)
  function dispose(){
    lifetime.abort()
    clear()
    main.replaceChildren()
    form.remove()
    window.removeEventListener('pagehide',dispose)
  }
  screen.addEventListener('close',dispose,{once:true})
  window.addEventListener('pagehide',dispose,{once:true})
  paint()
}
