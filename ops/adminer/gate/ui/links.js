import './links.css'
import {h, icon, button, field, input, select, dialog, toast} from './common.js'

const types=[
 ['frontend','Frontend','Globe','https://projekt.dk'],
 ['api','API','Server','https://api.projekt.dk/swagger'],
 ['github','GitHub','Link2','ejer/repo']
]

export function projectButton(db,me,route,compact=false){
 const projects=me.projects.filter(p=>p.databaseIds.includes(db.id))
 const count=projects.length
 if(!count&&!me.admin)return null
 const label=count===1?projects[0].name:count?'Projekter':'Nyt projekt'
 const hint=(count?'Åbn '+label+' for ':'Opret projekt med ')+db.name
 const open=()=>route('/',{view:'projects',project:count===1?projects[0].id:count?null:'new',db:count===1?null:db.id})
 const btn=button(compact?'':label,'Folder',open,compact?'quiet projects-compact':'projects-open',hint)
 if(compact&&count||count>1)btn.append(h('span','project-count',count))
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

// The editor works on the project's draft. Cancelling a project never
// publishes a partially edited link or changes the live audience.
export function projectLinks(links,onChange){
 const root=h('div','links-content')
 const groups=h('div','links-groups')
 root.append(groups)
 if(onChange)root.append(button('Tilføj link','Plus',()=>edit(null),'links-add'))

 function changed(){
  render()
  onChange()
 }
 async function copy(link){
  try{await navigator.clipboard.writeText(link.url);toast('Adressen er kopieret.')}
  catch{toast('Markér adressen og kopiér den manuelt. Browseren blokerede kopiering.',true)}
 }
 function remove(link){
  dialog('Fjern projektlink?',h('div','stack',h('strong','',link.name),h('code','links-address',link.url),
   h('p','muted','Linket fjernes, når du gemmer projektet.')),()=>{
   links.splice(links.indexOf(link),1)
   changed()
  },'Fjern link',true)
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
   onChange&&button('','Pencil',()=>edit(link),'quiet','Rediger link til '+name),
   onChange&&button('','Trash2',()=>remove(link),'quiet remove','Fjern link til '+name)))
 }
 function render(){
  groups.replaceChildren()
  for(const [kind,title,symbol] of types){
   const list=links.filter(link=>link.kind===kind)
   if(list.length)groups.append(h('section','',h('h3','links-type',icon(symbol,16),title),
    h('ul','',list.map(row))))
  }
  if(!links.length)groups.append(h('p','muted',onChange?'Tilføj projektets frontend, API eller GitHub-repo.':'Ingen projektlinks endnu.'))
 }
 function edit(link){
  const kind=select(types,link?.kind||'frontend','Type')
  const name=input('Udledes af adressen',link?.name||'',{'aria-label':'Navn',maxlength:80})
  const url=input('',link?.url||'',{'aria-label':'Adresse',required:true,maxlength:2048,inputmode:'url',
   autocapitalize:'none',spellcheck:'false',dir:'ltr'})
  const hint=h('small','muted')
  function update(){
   url.placeholder=types.find(([key])=>key===kind.value)[3]
   hint.textContent=kind.value==='github'?'Skriv ejer/repo eller indsæt en GitHub-adresse.':'Brug en adresse med https:// eller http://.'
  }
  kind.onchange=update
  update()
  dialog(link?'Rediger projektlink':'Tilføj projektlink',h('div','stack',
   h('div','links-fields',field('Type',kind),field('Navn (valgfrit)',name)),
   field('Adresse',url,hint),
   h('p','links-hint','Tilknyttede teams og brugere med adgang til mindst én af projektets databaser kan se linket. Undlad adgangskoder og tokens.')),
  ()=>{
   const type=kind.value,github=type==='github'
   const raw=url.value.trim()
   let value=address(raw,type,true)
   if(github){
    const repo=new URL(value).pathname.slice(1).replace(/\/$/,'').replace(/\.git$/i,'')
    const [owner,project]=repo.split('/')
    if(!project||project==='.'||project==='..'||project.length>100||owner.length>39||owner.startsWith('-')||owner.endsWith('-'))
     throw Error('Angiv ejer/repo eller et direkte link til et GitHub-repo.')
    value='https://github.com/'+repo
   }
   if(links.some(l=>l!==link&&l.kind===type&&(github?l.url.toLowerCase()===value.toLowerCase():l.url===value)))
    throw Error('Den adresse er allerede tilknyttet med samme type.')
   const parsed=new URL(value)
   const fallback=github?parsed.pathname.slice(1):parsed.host
   const item={id:link?.id??null,version:link?.version??0,kind:type,
    name:name.value.trim()||(fallback.length>80?fallback.slice(0,79)+'…':fallback),url:value}
   if(link)links[links.indexOf(link)]=item
   else links.push(item)
   changed()
  },link?'Opdater link':'Tilføj link')
 }
 render()
 return root
}
