import './join.css'
import {h, $, api, icon, input, select, field, button, toast, loading, failed, empty, friendly, dialog, num} from './common.js'

const requestUrl=(id,action)=>'/api/join-requests/'+encodeURIComponent(id)+'/'+action
const statuses={none:'Ikke medlem',pending:'Afventer svar',member:'Medlem',declined:'Afvist'}

async function submit(url,data,signal,message,refresh){
 let stale=false
 try{await api(url,data,signal)}
 catch(e){
  if(signal.aborted)return
  if(e.status!==404&&e.status!==409)throw e
  stale=true
 }
 if(signal.aborted)return
 // Retire this form before reloading. A failed refresh must never resubmit a decision.
 $('dialog').close()
 toast(stale?'Teamet eller ansøgningen har ændret sig. Tjek den opdaterede oversigt.':message,stale)
 await refresh()
}

export function joinDirectory(root,{route,refreshMe}){
 const controller=new AbortController(),{signal}=controller
 const count=h('span','count')
 const search=input('Søg efter teamnavn','',{type:'search'})
 const filter=select([['all','Alle teams'],...Object.entries(statuses)],'all','Filtrér efter status',draw)
 const update=button('Opdater status','RotateCw',()=>load(true))
 const list=h('div','panel')
 const feedback=h('span',{class:'sr',role:'status'})
 let teams

 function apply(team){
  const message=h('textarea',{rows:3,maxlength:300,class:'join-note',placeholder:'Fx hvilket hold du går på'})
  const length=h('small','muted','0 af 300 tegn')
  message.oninput=()=>{length.textContent=num(message.value.length)+' af 300 tegn'}
  dialog('Ansøg om medlemskab',[
   h('p','','Du søger om at blive medlem af ',h('strong','',team.name),'. En administrator gennemgår din ansøgning.'),
   field('Besked til administratoren (valgfri)',message,length)
  ],()=>submit('/api/team-directory/'+encodeURIComponent(team.id)+'/request',{message:message.value.trim()},
   signal,'Ansøgningen er sendt.',()=>load(true,team.id)),'Send ansøgning')
 }
 function withdraw(team){
  dialog('Træk ansøgning tilbage',h('p','','Vil du trække din ansøgning til ',h('strong','',team.name),' tilbage?'),
   ()=>submit(requestUrl(team.requestId,'withdraw'),{},signal,'Ansøgningen er trukket tilbage.',()=>load(true,team.id)),
   'Træk tilbage',true)
 }
 function row(t){
  const member=t.status==='member',pending=t.status==='pending',declined=t.status==='declined'
  const label=declined?'Ansøg igen':'Ansøg'
  const action=member?button('Se projekter','Folder',()=>route('/',{view:'projects',team:t.id}),'quiet','Se projekter for '+t.name):
   pending?button('Træk tilbage','X',()=>withdraw(t),'quiet remove','Træk tilbage (ansøgning til '+t.name+')'):
    button(label,'UserPlus',()=>apply(t),'',label+' om medlemskab af '+t.name)
  return h('li',{class:'join-team','data-team':t.id},
   h('span','dbicon',icon('Users',19)),h('strong','name',t.name),
   h('span','badge join-'+t.status,member&&icon('Check',14),pending&&icon('Clock3',14),statuses[t.status]),action)
 }
 function draw(){
  if(!teams)return
  const term=search.value.trim().toLocaleLowerCase('da')
  const matches=teams.filter(t=>(filter.value==='all'||filter.value===t.status)&&t.name.toLocaleLowerCase('da').includes(term))
  count.textContent=num(matches.length)
  feedback.textContent=matches.length===1?'1 team fundet':num(matches.length)+' teams fundet'
  list.replaceChildren(matches.length?h('ul','join-list',matches.map(row)):
   teams.length?empty('Ingen match','Prøv et andet teamnavn eller en anden status.',
    button('Nulstil filtre','RotateCw',()=>{search.value='';filter.value='all';draw();search.focus()})):
    empty('Ingen teams endnu','Du kan søge om medlemskab, når en administrator har oprettet et team.'))
 }
 async function load(refresh,focusId){
  teams=null
  count.hidden=true
  update.disabled=true
  list.replaceChildren(loading())
  try{
   const [result]=await Promise.all([api('/api/team-directory',undefined,signal),refresh&&refreshMe()])
   if(signal.aborted)return
   teams=result.sort((a,b)=>a.name.localeCompare(b.name,'da',{numeric:true}))
   count.hidden=false
   draw()
   if(focusId){
    const target=[...list.querySelectorAll('[data-team]')].find(row=>row.dataset.team===focusId)
    const next=target?.querySelector('button')||search
    next.focus({preventScroll:true})
   }
  }catch(e){
   if(!signal.aborted)list.replaceChildren(failed(e,()=>load(true,focusId)))
  }finally{update.disabled=false}
 }
 search.oninput=draw
 root.append(h('section','headline',h('div','',h('h1','','Teams',count),
  h('p','muted','Find dit team, ansøg om medlemskab, og følg din ansøgning her.')),update),
  h('div','join-tools',h('div','search',icon('Search'),search),filter),feedback,list)
 load(false)
 return ()=>controller.abort()
}

// Show every source, including access that overlaps another grant.
export function teamScope(team,me){
 const catalog=new Map(me.databases.map(db=>[db.id,db]))
 const all=[...team.databases,...team.projects.flatMap(p=>p.databases)]
 const full=d=>d.accessLevel==='edit'&&d.databaseId==='dev'
 const rights=databases=>databases.map(d=>{
  const db=catalog.get(d.databaseId),edit=d.accessLevel==='edit'
  return h('li','join-right',icon('Database',15),
   h('span','name',db?friendly(db):d.databaseId,!db&&h('small','muted','Ikke tilgængelig')),
   h('span','badge'+(edit?' write':''),icon(edit?'Pencil':'LockKeyhole',13),
    full(d)?'Fuld adgang':edit?'Redigering':'Kun læsning'))
 })
 return h('section','join-scope',
  h('h3','','Adgang via teamet'),
  h('p','muted',team.projects.length?'Medlemmer får adgang til disse projekter og deres links. ':'Ingen tilknyttede projekter. ',
   all.length?'Det højeste adgangsniveau gælder for hver database.':'Teamet giver ingen databaseadgang.'),
  all.some(full)&&h('p','warning','Fuld adgang til DEV omfatter også retten til at oprette, ændre og slette tabeller.'),
  team.projects.map(p=>h('section','join-source',
   h('h4','',icon('Folder',16),p.name),
   p.indirect?h('p','muted','Synligt via en fælles database. Giver ingen yderligere databaseadgang.'):
    p.databases.length?h('ul','join-list',rights(p.databases)):h('p','muted','Ingen databaseadgang via projektet.'))),
  team.databases.length>0&&h('section','join-source',
   h('h4','',icon('Database',16),'Direkte databaseadgang'),
   h('ul','join-list',rights(team.databases))))
}

export function approvalQueue({me,route,refreshMe,signal,reload,updatePending}){
 if(!me.admin)return h('div',{hidden:true})
 const count=h('span','count')
 const update=button('','RotateCw',load,'quiet','Opdater ansøgninger')
 const content=h('div','join-requests')
 const heading=h('h2',{tabindex:-1},'Ansøgninger',count)
 const queue=h('section','panel join-queue',h('div','line',heading,update),content)
 const date=new Intl.DateTimeFormat('da-DK',{dateStyle:'medium',timeStyle:'short'})
 async function refresh(){
  update.disabled=true
  content.replaceChildren(h('p',{class:'muted',role:'status'},'Opdaterer teams…'))
  try{
   await refreshMe()
   if(signal.aborted)return
   await reload()
   if(!signal.aborted)document.querySelector('.join-queue h2')?.focus({preventScroll:true})
  }catch(e){
   if(!signal.aborted)content.replaceChildren(failed(e,refresh))
  }finally{update.disabled=false}
 }
 function row({id,team,user,message,createdAt}){
  const person=user.displayName||user.email||user.id
  const email=()=>user.email&&user.email!==person&&h('small','muted',user.email)
  const note=()=>message&&h('p','join-message',message)
  const blocked=user.id===me.sub?'En anden administrator skal godkende din ansøgning.':
   user.isDisabled?'Brugeren er inaktiv i Mercantec Auth.':''
  function decide(approve){
   if(approve&&blocked)return
   dialog(approve?'Godkend medlemskab':'Afvis ansøgning',[
    h('div','',h('p','',h('strong','',person),' søger om medlemskab af ',h('strong','',team.name),'.'),email()),
    note(),approve?teamScope(team,me):h('p','muted','Brugeren kan søge igen efter et afslag.')
   ],()=>submit(requestUrl(id,approve?'approve':'decline'),{revision:team.revision},signal,
    approve?'Medlemskabet er godkendt.':'Ansøgningen er afvist.',refresh),
    approve?'Godkend':'Afvis',!approve)
  }
  const approve=button('Godkend','Check',()=>decide(true),'','Godkend '+person+' i '+team.name)
  approve.disabled=!!blocked
  return h('li','join-request',
   h('div','name',h('strong','',person),email(),h('small','muted',date.format(new Date(createdAt)))),
   h('div','name',button(team.name,null,()=>route('/admin',{view:'teams',team:team.id}),'textlink'),
    note(),blocked&&h('p','warning',blocked)),
   h('div','actions',button('Afvis','X',()=>decide(false),'quiet remove','Afvis '+person+' i '+team.name),approve))
 }
 async function load(){
  update.disabled=true
  count.hidden=true
  content.replaceChildren(h('p',{class:'muted',role:'status'},'Henter ansøgninger…'))
  try{
   const list=await api('/api/join-requests',undefined,signal)
   if(signal.aborted)return
   count.hidden=false
   count.textContent=num(list.length)
   updatePending(list.length)
   content.replaceChildren(list.length?h('ul','join-list',list.map(row)):
    h('p',{class:'muted',role:'status'},'Ingen ansøgninger venter på svar.'))
  }catch(e){
   if(!signal.aborted)content.replaceChildren(failed(e,load))
  }finally{update.disabled=false}
 }
 load()
 return queue
}
