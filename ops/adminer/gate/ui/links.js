import './links.css'
import {h, $, icon, button, field, input, select, dialog, friendly, request, failed} from './common.js'

const types=[
 ['frontend','Frontend','Globe','https://projekt.dk'],
 ['api','API','Server','https://api.projekt.dk/swagger'],
 ['github','GitHub','Link2','ejer/repo']
]

export function linksButton(db,admin,compact=false,onChanged=()=>{}){
 const btn=button('',null,()=>openLinks(db,admin,sync),compact?'quiet links-compact':'links-open')
 function paint(){
  const n=db.links?.length||0
  const label='Projektlinks til '+friendly(db)+(n?' ('+n+')':'')
  btn.title=label
  btn.setAttribute('aria-label',label)
  btn.hidden=compact&&!admin&&!n
  btn.replaceChildren(icon('Network'))
  if(!compact)btn.append('Projektlinks')
  if(n)btn.append(h('span','links-count',n))
 }
 function sync(links){
  const changed=JSON.stringify(db.links||[])!==JSON.stringify(links)
  db.links=links
  paint()
  if(changed)onChanged()
 }
 paint()
 return btn
}

// A GitHub shorthand is only accepted on input. Never turn an arbitrary
// stored scheme or a URL containing user credentials into an active link.
function address(value,kind,editing=false){
 let raw=value.trim()
 if(kind==='github'&&editing&&!/^https?:\/\//i.test(raw))
  raw='https://github.com/'+raw.replace(/^(?:www\.)?github\.com\//i,'')
 let url
 try{url=new URL(raw)}catch{}
 if(!url||!/^https?:\/\//i.test(raw)||/[\s\\]/.test(raw))
  throw Error('Brug en fuld adresse, der begynder med https:// eller http://.')
 let parameters=url.search+url.hash
 try{parameters=decodeURIComponent(parameters)}catch{}
 if(url.username||url.password||/[?#&;](?:[^?#&;=]*token|password|passwd|secret|client_secret|api[_-]?key|key|signature|sig|code|authorization|x-amz-signature)\s*=/i.test(parameters))
  throw Error('Fjern loginoplysninger, adgangskoder og tokens fra adressen.')
 if(kind==='github'&&(!/^(?:www\.)?github\.com$/.test(url.hostname)||url.port||!/^\/[a-z\d-]+\/[a-z\d._-]+\/?$/i.test(url.pathname)||url.search||url.hash))
  throw Error('Skriv ejer/repo eller indsæt adressen til projektet på github.com.')
 return url.href
}

function openLinks(db,admin,sync){
 const modal=$('dialog'),lifetime=new AbortController()
 const main=h('div','links-content')
 const notice=h('div',{class:'links-notice',role:'status'})
 const {form,confirm}=dialog('Projektlinks',[
  h('div','links-db',icon('Database',16),h('strong','',friendly(db)),h('code','muted',db.port)),main,notice
 ],submit)
 const footer=form.querySelector('footer')
 const error=form.querySelector('.formerror')
 const live=()=>modal.open&&form.isConnected&&!lifetime.signal.aborted
 modal.addEventListener('close',()=>lifetime.abort(),{once:true})
 let pending
 function inform(text,problem=false){
  notice.classList.toggle('error',problem)
  notice.textContent=text
 }
 function panel(title,body,actions){
  form.querySelector('h2').textContent=title
  main.replaceChildren(body)
  footer.replaceChildren(...actions)
  error.textContent=''
  inform('')
  form.querySelector('.dialogbody').scrollTop=0
 }
 const close=button('Luk',null,()=>modal.close())
 async function load(){
  pending=null
  panel('Projektlinks',h('p','muted','Henter links…'),[close])
  try{
   const links=await request(db,'links',{},lifetime.signal)
   if(!live())return
   sync(links)
   list()
  }catch(e){if(live())panel('Projektlinks',failed(e,load),[close])}
 }
 async function copy(link){
  try{
   await navigator.clipboard.writeText(link.url)
   inform('Adressen er kopieret.')
  }catch{inform('Markér adressen og kopiér den manuelt. Browseren blokerede kopiering.',true)}
 }
 function row(link){
  let href
  try{href=address(link.url,link.kind)}catch{}
  const name=link.name||link.url
  const anchor=href?h('a',{href,target:'_blank',rel:'noopener noreferrer',referrerpolicy:'no-referrer',
    class:'links-anchor',title:'Åbn i en ny fane'},h('strong','',name),icon('ArrowUpRight',16),
    h('code',{dir:'ltr'},link.url)):
   h('p','warning','Ugyldig adresse')
  return h('li','links-row',anchor,h('div','actions compact',
   href&&button('','Copy',()=>copy(link),'quiet','Kopiér link til '+name),
   admin&&button('','Pencil',()=>edit(link),'quiet','Rediger link til '+name),
   admin&&button('','Trash2',()=>remove(link),'quiet remove','Fjern link til '+name)))
 }
 function list(){
  pending=null
  const groups=h('div','links-groups')
  for(const [kind,title,symbol] of types){
   const links=db.links.filter(link=>link.kind===kind)
   if(links.length)groups.append(h('section','',h('h3','links-type',icon(symbol,16),title),
    h('ul','',links.map(row))))
  }
  if(!groups.childElementCount)groups.append(h('div','links-blank',icon('Network',28),h('h3','','Ingen projektlinks endnu'),
   h('p','muted',admin?'Tilføj links til projektets frontend, API eller GitHub.':'En administrator kan tilføje projektets adresser her.')))
  const actions=[close]
  if(admin)actions.push(button('Tilføj link','Plus',()=>edit(null),'primary'))
  panel('Projektlinks',groups,actions)
 }
 function action(title,body,label,danger=false){
  confirm.className=danger?'danger':'primary'
  confirm.textContent=label
  const cancel=button('Annuller',null,list)
  panel(title,body,[cancel,confirm])
  return cancel
 }
 function edit(link){
  if(!admin)return
  const kind=select(types,link?.kind||'frontend','Type')
  const name=input('Udledes af adressen',link?.name||'',{'aria-label':'Navn',maxlength:80})
  const url=input('',link?.url||'',{'aria-label':'Adresse',required:true,maxlength:2048,inputmode:'url',
   autocapitalize:'none',spellcheck:'false',dir:'ltr'})
  const hint=h('small','muted')
  function update(){
   const github=kind.value==='github'
   url.placeholder=types.find(([key])=>key===kind.value)[3]
   hint.textContent=github?'Skriv ejer/repo eller indsæt en GitHub-adresse.':'Brug en adresse med https:// eller http://.'
  }
  kind.onchange=update
  update()
  pending=()=>{
   const value=url.value.trim()
   address(value,kind.value,true)
   return ['save-link',{id:link?.id??null,version:link?.version??0,kind:kind.value,name:name.value.trim(),url:value}]
  }
  action(link?'Rediger projektlink':'Tilføj projektlink',h('div','stack',
   h('div','links-fields',field('Type',kind),field('Navn (valgfrit)',name)),
   field('Adresse',url,hint),
   h('p','links-hint','Alle med adgang til databasen kan se linket. Undlad adgangskoder og tokens.')),
   link?'Gem ændringer':'Tilføj link')
  if(link)name.focus()
  else kind.focus()
 }
 function remove(link){
  if(!admin)return
  pending=()=>['remove-link',{id:link.id,version:link.version}]
  action('Fjern projektlink?',h('div','stack',h('strong','',link.name),h('code','links-address',link.url),
   h('p','muted','Linket fjernes for alle med adgang til databasen. Selve projektet bevares.')),'Fjern link',true).focus()
 }
 async function submit(){
  if(!pending||!admin)return false
  const [operation,data]=pending()
  try{
   const links=await request(db,operation,data)
   sync(links)
   if(live()){
    list()
    inform(operation==='remove-link'?'Linket er fjernet.':'Linket er gemt.')
    close.focus()
   }
  }catch(e){
   if(live()&&(e.status===409||e.status===404))
    notice.replaceChildren(button('Kassér ændringer og hent seneste','RotateCw',load))
   throw e
  }
  return false
 }
 load()
}
