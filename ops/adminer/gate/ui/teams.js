import './teams.css'
import {approvalQueue} from './join.js'
import {h, api, icon, input, select, field, button, toast, loading, failed, empty, friendly, badge, dialog, num} from './common.js'

const levels={none:'Ingen adgang',read:'Kun læsning',edit:'Redigering'}
const count=(n,one,many)=>num(n)+' '+(n===1?one:many)
const person=u=>u.displayName||u.email||u.id
const searchBox=term=>h('div','search',icon('Search'),term)
const sortBy=key=>(a,b)=>key(a).localeCompare(key(b),'da',{numeric:true})
const teamRoute=team=>({view:'teams',team})

export function teams(root,{me,params,route,refreshMe,reload,updatePending}){
 const controller=new AbortController(),{signal}=controller
 const catalog=new Map(me.databases.map(d=>[d.id,d]))
 const selected=params.get('team')
 const show=id=>route('/admin',teamRoute(id))
 const dbName=id=>catalog.has(id)?friendly(catalog.get(id)):id
 const projectsFor=t=>me.projects.filter(p=>p.teams.some(member=>member.id===t.id))
 const rights=(t,direct)=>{
  const map=new Map(direct)
  for(const p of projectsFor(t))for(const a of p.access)
   if(a.teamId===t.id&&(a.accessLevel==='edit'||!map.has(a.databaseId)))map.set(a.databaseId,a.accessLevel)
  return map
 }
 const back=()=>show()
 let dirty=false,saving=false,lookup,timer
 const cleanup=()=>{controller.abort();lookup?.abort();clearTimeout(timer)}
 cleanup.canLeave=()=>!saving&&(!dirty||window.confirm('Forlad teamet uden at gemme ændringerne?'))
 window.addEventListener('beforeunload',event=>{
  if(dirty||saving){event.preventDefault();event.returnValue=true}
 },{signal})

 async function load(){
  root.replaceChildren(loading())
  try{
   const list=await api('/api/teams',undefined,signal)
   if(signal.aborted)return
   root.replaceChildren()
   if(!selected)return overview(list)
   const team=list.find(t=>t.id===selected)
   if(!team&&selected!=='new'){
    root.append(empty('Teamet findes ikke','Det kan være blevet slettet.',button('Alle teams','ArrowLeft',back)))
    return
   }
   editor(team||{id:null,version:0,name:'',members:[],databases:[]})
  }catch(e){if(!signal.aborted)root.replaceChildren(failed(e,load))}
 }

 function overview(list){
  const search=input('Søg i teams, medlemmer, projekter og databaser','',{type:'search'})
  const rows=h('div','panel team-list')
  const total=h('span','count',num(list.length))
  const create=()=>show('new')
  root.append(h('section','headline',h('div','',h('h1','','Teams',total),
   h('p','muted','Saml medlemmer, og knyt teamet til et eller flere projekter.')),
   button('Nyt team','Plus',create,'primary')))
  root.append(approvalQueue({me,route,refreshMe,signal,reload,updatePending}))
  if(!list.length){
   root.append(h('section','panel team-empty',icon('Users',30),h('h2','','Opret dit første team'),
    h('p','muted','Vælg medlemmer fra Mercantec Auth og et adgangsniveau for hver database.'),
    button('Opret team','UserPlus',create)))
   return
  }
  list.sort(sortBy(t=>t.name))
  root.append(h('div','team-search',searchBox(search)),rows)
  function draw(){
   const term=search.value.toLowerCase().trim()
   const matches=list.filter(t=>[t.name,...t.members.flatMap(u=>[person(u),u.email]),
    ...projectsFor(t).map(p=>p.name),
    ...[...rights(t,t.databases.map(d=>[d.databaseId,d.accessLevel])).keys()].flatMap(id=>[dbName(id),catalog.get(id)?.database])]
    .some(v=>v?.toLowerCase().includes(term)))
   total.textContent=num(matches.length)
   rows.replaceChildren(...matches.map(t=>{
    const b=button('',null,()=>show(t.id),'team-entry','Åbn '+t.name)
    const assigned=rights(t,t.databases.map(d=>[d.databaseId,d.accessLevel]))
    const preview=[...assigned].slice(0,3).map(([id,level])=>h('span','badge'+(level==='edit'?' write':''),
     icon(level==='edit'?'Pencil':'LockKeyhole',13),h('span',{title:levels[level]+' i '+dbName(id)},dbName(id))))
    b.append(h('span','dbicon',icon('Users',20)),h('span','name',h('strong','',t.name),
     h('small','muted',count(t.members.length,'medlem','medlemmer')+', '+count(projectsFor(t).length,'projekt','projekter')+', '+count(assigned.size,'database','databaser'))),
     h('span','actions',preview,assigned.size>3&&h('span','muted','+'+(assigned.size-3))),icon('ChevronRight'))
    return b
   }))
   if(!matches.length)rows.append(empty('Ingen match','Prøv et andet søgeord.',button('Ryd søgning','X',()=>{
    search.value='';draw();search.focus()
   })))
  }
  search.oninput=draw
  draw()
 }

 function editor(team){
  const create=!team.id
  const members=new Map(team.members.map(u=>[u.id,u]))
  const originalMembers=new Set(members.keys())
  const assigned=new Map(team.databases.map(x=>[x.databaseId,x.accessLevel]))
  const original=new Map(assigned)
  const preselect=params.get('db')
  const fromAccess=catalog.has(preselect)
  const returnToAccess=()=>route('/admin',{db:preselect})
  const leave=fromAccess?returnToAccess:back
  if(fromAccess&&!assigned.has(preselect))assigned.set(preselect,'read')
  const name=input('Fx H1 software',team.name,{'aria-label':'Teamnavn',maxlength:80,required:true})
  const people=h('div','team-people'),results=h('div','team-hits')
  const search=input('Søg efter navn eller e-mail','',{type:'search'})
  const notice=h('small',{class:'muted',role:'status'},'Skriv mindst to tegn for at søge i Mercantec Auth.')
  const memberCount=h('span','count'),dbCount=h('span','count')
  const memberFilter=input('Find medlem i teamet','',{type:'search'})
  const filterBox=searchBox(memberFilter)
  const status=h('span',{class:'muted',role:'status'})
  const save=button(create?'Opret team':'Gem ændringer','Check',review,'primary')
  const conflict=h('div','team-conflict')
  const dbList=h('div','team-databases')
  const attached=projectsFor(team)
  const summaryFor=p=>p.access.filter(a=>a.teamId===team.id).map(a=>dbName(a.databaseId)+' · '+levels[a.accessLevel]).join(', ')||'Ingen databaseadgang'
  const subtitle='Direkte tildelinger gælder ved siden af projekterne. Det højeste adgangsniveau gælder.'
  const direct=h('details',{class:'team-direct',open:fromAccess||assigned.size>0?'':null},
   h('summary','',icon('ChevronRight',16),'Direkte databaseadgang',dbCount),h('p','muted',subtitle),dbList)
  root.append(button(fromAccess?'Tilbage til adgang':'Alle teams','ArrowLeft',leave,'quiet team-back'),
   h('section','headline team-heading',h('h1','',create?'Nyt team':team.name),
    !create&&button('Slet team','Trash2',removeTeam,'quiet remove')),
   h('div','team-name',field('Teamnavn',name)),conflict,
   h('div','split team-edit',
    h('section','panel pad',h('h2','','Medlemmer',memberCount),searchBox(search),notice,results,filterBox,people),
    h('section','panel pad',h('h2','','Projekter',h('span','count',attached.length)),
     !attached.length&&h('p','muted',create?'Gem teamet, og vælg derefter et projekt.':'Tilknyt teamet ved at redigere et projekt.'),
     attached.map(p=>h('div','person',icon('Folder',18),h('div','name',
      button(p.name,null,()=>route('/',{view:'projects',project:p.id}),'textlink'),
      h('small','muted',summaryFor(p))))),
     !create&&h('div','actions',button('Alle projekter','Folder',()=>route('/',{view:'projects'})),
      button('Nyt projekt','Plus',()=>route('/',{view:'projects',project:'new',team:team.id}))),direct)),
   h('div','line team-save',status,h('div','actions',button('Annuller',null,leave,'quiet'),save)))

  let matches=[]
  const added=()=>[...members.values()].filter(u=>!originalMembers.has(u.id))
  const removed=()=>team.members.filter(u=>!members.has(u.id))
  const changed=()=>[...new Set([...assigned.keys(),...original.keys()])].filter(id=>assigned.get(id)!==original.get(id))
  function update(){
   dirty=name.value.trim()!==team.name||added().length>0||removed().length>0||changed().length>0
   save.disabled=!dirty||!name.value.trim()||!!conflict.childElementCount
   memberCount.textContent=num(members.size)
   dbCount.textContent=num(assigned.size)
   status.textContent=dirty?'Ugemte ændringer':'Alle ændringer er gemt'
   if(create&&!dirty)status.textContent='Giv teamet et navn for at komme i gang.'
   if(dirty&&!name.value.trim())status.textContent='Angiv et teamnavn.'
  }

  function memberRow(u,hit){
   const label=person(u),included=members.has(u.id)
   const action=hit&&included?h('span','badge',icon('Check',13),'Tilføjet'):
    button(hit?'Tilføj':'Fjern',hit?'Plus':'X',()=>{
     if(hit)members.set(u.id,u)
     else members.delete(u.id)
     drawMembers();drawResults();update()
    },hit?'':'quiet remove',(hit?'Tilføj ':'Fjern ')+label)
   return h('div','person',h('span','avatar',icon('Users',16)),h('div','name',h('strong','',label),
    u.email&&u.email!==label&&h('small','muted',u.email),
    u.isDisabled&&h('small','warning','Inaktiv bruger'),
    u.id===me.sub&&h('small','muted','Dig')),action)
  }
  function drawMembers(){
   filterBox.hidden=members.size<9&&!memberFilter.value
   const term=memberFilter.value.toLowerCase().trim()
   const visible=[...members.values()].filter(u=>[person(u),u.email].join(' ').toLowerCase().includes(term))
   people.replaceChildren(...visible.sort(sortBy(person)).map(u=>memberRow(u,false)))
   if(!visible.length)people.append(h('p','muted team-blank',members.size?'Ingen match i teamet.':'Ingen medlemmer endnu.'))
  }
  function drawResults(){
   results.replaceChildren(...matches.map(u=>memberRow(u,true)))
  }
  search.oninput=()=>{
   lookup?.abort();clearTimeout(timer);matches=[];drawResults()
   const term=search.value.trim()
   if(term.length<2){notice.textContent='Skriv mindst to tegn for at søge i Mercantec Auth.';return}
   const request=lookup=new AbortController()
   notice.textContent='Søger i Mercantec Auth…'
   timer=setTimeout(async()=>{
    try{
     const users=await api('/api/users?includeSelf=true&q='+encodeURIComponent(term),undefined,request.signal)
     if(request.signal.aborted)return
     matches=users
     notice.textContent=matches.length?'Resultater fra Mercantec Auth':'Ingen brugere fundet.'
     drawResults()
    }catch(e){if(!request.signal.aborted)notice.textContent=e.message}
   },260)
  }
  memberFilter.oninput=drawMembers
  name.oninput=update
  for(const [id,level] of assigned){
   if(catalog.has(id))continue
   const unavailable=h('div','team-db',icon('CircleAlert'),h('div','name',id,h('small','warning','Utilgængelig database'),h('small','muted',levels[level])),
    button('Fjern','X',()=>{assigned.delete(id);unavailable.remove();update()},'quiet remove','Fjern '+id))
   dbList.append(unavailable)
  }
  for(const db of catalog.values()){
   const label=dbName(db.id)
   const choices=Object.entries(levels).filter(([level])=>level!=='edit'||db.supportsEdit)
   const choice=select(choices,assigned.get(db.id)||'none','Adgang til '+label,level=>{
    if(level==='none')assigned.delete(db.id)
    else assigned.set(db.id,level)
    update()
   })
   const row=h('div','team-db',badge(db),h('div','name',h('strong','',label),
    h('small','muted',label===db.database?'Postgres Lab':db.database, ' / ',db.port)),choice)
   if(db.id===preselect)dbList.prepend(row)
   else dbList.append(row)
  }
  drawMembers();update()
  if(create)name.focus()

  async function commit(deleting,payload){
   saving=true
   try{
    const saved=await api(deleting?'/api/teams/'+team.id+'/delete':'/api/teams',payload)
    dirty=false
    let message=deleting?'Teamet er slettet':create?'Teamet er oprettet':'Teamet er gemt'
    try{await refreshMe()}catch{message+='. Genindlæs siden for at opdatere din adgang.'}
    if(signal.aborted)return
    saving=false
    toast(message)
    if(fromAccess)returnToAccess()
    else show(deleting?undefined:saved.id)
   }catch(e){
    if(e.status===409||e.status===404){
     save.disabled=true
     conflict.replaceChildren(h('p','warning',e.message),button('Hent seneste','RotateCw',()=>show(team.id)))
    }
    throw e
   }finally{saving=false}
  }
  function review(){
   const data={id:team.id,version:team.version,name:name.value.trim(),memberIds:[...members.keys()],
    databases:[...assigned].map(([databaseId,accessLevel])=>({databaseId,accessLevel}))}
   const names=users=>users.map(u=>u.email&&u.email!==person(u)?person(u)+' ('+u.email+')':person(u)).join(', ')
   const changes=added().length?[...new Set([...assigned.keys(),...changed()])]:changed()
   const effective=rights(team,assigned)
   const editors=[...effective.keys()].filter(id=>effective.get(id)==='edit')
   const summary=[h('p','',h('strong','',data.name),' får '+count(members.size,'medlem','medlemmer')+' og adgang til '+count(effective.size,'database','databaser')+'.')]
   for(const p of attached)summary.push(h('p','',h('strong','',p.name),' · ',summaryFor(p)))
   if(added().length)summary.push(h('p','',h('strong','','Tilføjes '),names(added())))
   if(removed().length)summary.push(h('p','',h('strong','','Fjernes '),names(removed())))
   if(changes.length)summary.push(h('div','stack',h('strong','','Direkte adgang'),changes.map(id=>h('div','line',h('span','name',dbName(id)),h('strong','',levels[assigned.get(id)||'none'])))))
   if(editors.length)summary.push(h('p','warning','Alle medlemmer kan tilføje, rette, slette og importere rækker i '+editors.map(dbName).join(', ')+'.'+
    (editors.some(id=>catalog.get(id)?.canDdl)?' I DEV kan de også ændre databasestrukturen.':'')))
   if(added().some(u=>u.id===me.sub))summary.push(h('p','muted','Din egen tilmelding kræver fortsat Admin-rollen.'))
   dialog(create?'Opret team?':'Gem ændringer?',summary,()=>commit(false,data),create?'Opret team':'Gem ændringer')
  }
  function removeTeam(){
   dialog('Slet team?',[
    h('p','',h('strong','',team.name),' slettes. '+count(team.members.length,'medlem mister','medlemmer mister')+' adgang gennem teamet.'),
    attached.length>0&&h('p','', 'Teamet fjernes også fra '+attached.map(p=>p.name).join(', ')+'.'),
    h('p','muted','Adgang gennem andre teams og personlige invitationer bevares.'),
    dirty&&h('p','warning','Ugemte ændringer går tabt.')
   ],()=>commit(true,{version:team.version}),'Slet team',true)
  }
 }
 load()
 return cleanup
}
