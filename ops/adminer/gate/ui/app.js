import './style.css'
import {h,$,api,icon,input,select,button,toast,grid,empty,loading,right,badge,friendly,dialog,canLeaveDialog,confirmAction,failed,invoke} from './common.js'
import {workspace} from './workspace.js'
import {connectionButton} from './connection.js'
import {projectButton} from './links.js'
import {projects} from './projects.js'
import {teams} from './teams.js'
import {joinDirectory} from './join.js'
import {themeButton} from './theme.js'

let me, cleanup, directoryRequest, catTimer
const root=$('root')
let index=history.state?.index??0,restoring=false
history.replaceState({index},'',location.href)
const canLeave=()=>!cleanup?.canLeave||cleanup.canLeave()
const query=()=>new URLSearchParams(location.search)
const route=(path,params={})=>{
 if(!canLeave())return
 const url=new URL(path,location.origin)
 for(const [k,v] of Object.entries(params))if(v!=null&&v!=='')url.searchParams.set(k,v)
 history.pushState({index:++index},'',url)
 render()
}
function filters(changes){
 const u=new URL(location.href)
 for(const [key,val] of Object.entries(changes))if(val)u.searchParams.set(key,val);else u.searchParams.delete(key)
 history.replaceState({index},'',u)
}
const initial=name=>name?.trim().split(/\s+/).slice(0,2).map(s=>s[0]).join('').toUpperCase()||'–'
function matchesDatabase(db,term){
 const needle=term.trim().toLowerCase()
 return !needle||[db.name,db.host,db.port,db.database,...me.projects.filter(p=>p.databaseIds.includes(db.id))
  .flatMap(p=>[p.name,...p.links.flatMap(l=>[l.kind,l.name,l.url])])]
  .join(' ').toLowerCase().includes(needle)
}
function chooseDb(next){
 const term=input('Søg i databaser og projektlinks')
 const result=h('div','stack')
 function update(){
  const list=me.databases.filter(d=>matchesDatabase(d,term.value))
  result.replaceChildren(...list.map(d=>button(friendly(d),'Database',()=>{$('dialog').close();next(d)},'pick')))
  if(!list.length)result.append('Ingen databaser fundet.')
 }
 term.oninput=update;update()
 dialog('Vælg database',[term,result])
}
async function logout(){
 if(!canLeave())return
 await api('/auth/logout',{})
 cleanup?.()
 sessionStorage.clear()
 location.replace('/signed-out')
}
function render(){
 if($('dialog').open)$('dialog').close()
 cleanup?.();cleanup=null;directoryRequest?.abort();clearTimeout(catTimer)
 const p=query(), admin=location.pathname==='/admin'&&me.admin
 const teamView=p.get('view')==='teams'
 const db=me.databases.find(x=>x.id===p.get('db'))
 const sql=!admin&&p.get('view')==='sql'
 const projectView=!admin&&(p.get('view')==='projects'||(!p.size&&(me.admin||me.projects.length)))
 const home=()=>route('/',{view:'databases'})
 const openSql=d=>route('/',{db:d.id,view:'sql'})
 const teamNav=button('Teams','Users',()=>route(me.admin?'/admin':'/',{view:'teams'}),teamView?'active':'')
 const updatePending=n=>{
  me.pendingJoins=n
  teamNav.querySelector('.count')?.remove()
  teamNav.title=n>0?'Teams · '+n+' afventer svar':'Teams'
  if(n>0)teamNav.append(h('span','count',n))
 }
 if(me.admin)updatePending(me.pendingJoins)
 $('top').replaceChildren(h('div','topinner',
  h('a',{href:'/',class:'brand','aria-label':'Mercantec Data Studio'},icon('Database',23),h('span','', 'Data Studio'),h('small','', 'Mercantec')),
  h('nav',{'aria-label':'Hovedmenu'},
   button('Projekter','Folder',()=>route('/',{view:'projects'}),projectView?'active':''),
   button('Databaser','Layers3',home,!admin&&!sql&&!projectView&&!teamView?'active':''),
   me.databases.length>0&&button('SQL-editor','SquareTerminal',()=>db?openSql(db):chooseDb(openSql),sql?'active':''),
   me.admin&&button('Adgang','KeyRound',()=>route('/admin',{db:db?.id}),admin&&!teamView?'active':''),
   teamNav),
  h('div','account',themeButton(),h('span','avatar',initial(me.name)),h('div','who',me.name,me.admin&&h('small','muted','Administrator')),
   button('','LogOut',logout,'quiet','Log ud'))))
 root.className=(db&&!admin&&!projectView&&!teamView)?'work':'page'
 root.replaceChildren()
 if(projectView)cleanup=projects(root,{me,params:p,route,refreshMe})
 else if(teamView)cleanup=(me.admin?teams:joinDirectory)(root,{me,params:p,route,refreshMe,reload:render,updatePending})
 else if(admin)access(db||me.databases[0])
 else if(db)cleanup=workspace(root,{me,db,params:p,route,filters,chooseDb})
 else homePage()
}
function homePage(){
 const p=query(),term=input('Søg i databaser og projektlinks',p.get('q')||'',{type:'search'})
 const store='studio-stars:'+me.sub
 const stars=new Set(JSON.parse(sessionStorage.getItem(store)||'[]'))
 let sort=p.get('sort')||'default',group=p.get('group')||'all'
 const groups=h('div','tabs'),list=h('div','panel catalog')
 const change=(x)=>{group=x;filters({group:x==='all'?'':x});update()}
 const count=h('span','count',me.databases.length)
 function update(){
  groups.replaceChildren(...[['all','Alle'],['stars','Favoritter'],['projects','Med projekt'],['lab','Lab']].map(([key,title])=>
   button(title,key==='stars'?'Star':null,()=>change(key),group===key?'active':'')))
  const dbs=me.databases.filter(d=>matchesDatabase(d,term.value)&&
   (group==='all'||(group==='stars'?stars.has(d.id):group==='lab'?d.id.startsWith('lab-'):me.projects.some(p=>p.databaseIds.includes(d.id)))))
  if(sort==='name')dbs.sort((a,b)=>friendly(a).localeCompare(friendly(b),'da'))
  if(sort==='port')dbs.sort((a,b)=>a.port-b.port)
  if(sort==='default')dbs.sort((a,b)=>Number(stars.has(b.id))-Number(stars.has(a.id)))
  count.textContent=dbs.length
  if(!dbs.length){list.replaceChildren(empty(me.databases.length?'Ingen match':'Ingen tildelte databaser',
   me.databases.length?'Skift filter, eller prøv en anden søgning.':'Find dit team, og ansøg om at blive medlem.',
   !me.databases.length&&button('Find et team','Users',()=>route('/',{view:'teams'}),'primary'),
   me.databases.length>0&&button('Nulstil filtre','RotateCw',()=>{term.value='';filters({q:''});change('all')})));return}
  list.replaceChildren(grid(['Database','PostgreSQL-vært','Port','Adgang',h('span','sr','Handlinger')],dbs.map(d=>{
   const open=()=>route('/',{db:d.id})
   const name=friendly(d)
   const star=button('','Star',()=>{if(stars.has(d.id))stars.delete(d.id);else stars.add(d.id)
    sessionStorage.setItem(store,JSON.stringify([...stars])); update()},'quiet fav '+(stars.has(d.id)?'on':''),(stars.has(d.id)?'Fjern fra favoritter, ':'Føj til favoritter, ')+name)
   star.setAttribute('aria-pressed',String(stars.has(d.id)))
   return h('tr',{onclick:e=>{if(!e.target.closest('button'))open()}},
    h('td','',h('div','identity',star,badge(d),h('div','name',button(name,null,open,'textlink'),h('small','muted',name===d.database?'Postgres Lab':d.database)))),
    h('td','host',d.host),h('td','',h('code','port',d.port)),h('td','',right(d),teamLine(me.teamAccess?.[d.id])),
    h('td','',h('div','actions end',projectButton(d,me,route,true),connectionButton(d,true),me.admin&&button('','Users',()=>route('/admin',{db:d.id}),'quiet','Administrer adgang til '+name),
     button('','SquareTerminal',()=>route('/',{db:d.id,view:'sql'}),'quiet','SQL-editor til '+name),
     button('','ChevronRight',open,'quiet','Åbn '+name))))
  }),'catalogTable'))
 }
 term.oninput=()=>{filters({q:term.value});update()}
 root.append(h('section','headline',h('div','',h('h1','', 'Databaser',count),h('p','muted','Vælg en forbindelse for at se tabeller, redigere data eller skrive SQL.')),
 h('div','actions',button('','RotateCw',start,'','Opdater databaser'),me.databases.length>0&&button('Ny forespørgsel','Plus',()=>chooseDb(d=>route('/',{db:d.id,view:'sql'})),'primary'))))
 if(me.labUnavailable)root.append(h('p','warning','Ingen aktive Lab-databaser blev fundet.'))
 root.append(h('div','line tools',groups,h('div','actions',h('div','search',icon('Search'),term),
 select([['default','Standard'],['name','Navn'],['port','Port']],sort,'Sortering',s=>{sort=s;filters({sort});update()}))),list)
 update()
}
const levels={read:'Kun læsning',edit:'Redigering'}
function teamLine(sources){
 if(!sources?.length)return null
 return h('small','muted team-origin','Via '+sources.map(s=>s.name+(s.projectName?' i '+s.projectName:'')+' ('+levels[s.accessLevel].toLowerCase()+')').join(', '))
}
function access(db){
 if(!db){root.append(empty('Ingen databaser','Kataloget er tomt. Prøv at hente databaserne igen.',button('Opdater','RotateCw',start)));return}
 const chooser=select(me.databases.map(d=>[d.id,friendly(d)+' ('+d.port+')']),db.id,'Database',id=>route('/admin',{db:id}))
 const people=h('div','stack',loading()),results=h('div','stack')
 const search=input('Søg efter navn eller e-mail','',{type:'search'})
 const notice=h('p',{class:'muted',role:'status'},'Skriv mindst to tegn for at søge i Mercantec Auth.')
 const own=h('div','actions own-access')
 const teamPanel=h('section','panel pad team-assignments',loading())
 let grants=[],matches=[],busy=false,ready=false,assignedTeams=[],available=[]
 const personal=(me.projectAssignments||[]).filter(a=>a.databaseId===db.id)
 const inherited=id=>assignedTeams.filter(t=>t.members.some(u=>u.id===id)).map(t=>({name:t.name,accessLevel:t.level,projectName:t.project?.name}))
  .concat(personal.filter(a=>a.userId===id).map(a=>({name:'Personlig adgang',accessLevel:a.accessLevel,projectName:a.name})))
 root.append(h('div','headline',h('div','',h('h1','', 'Adgang'),h('p','muted','Adgangen gælder i Data Studio og for personlige login fra Tilslut lokalt.'))),
 h('div','line panel context',h('div','actions db-choice',badge(db),chooser),own,h('div','actions',projectButton(db,me,route),button('Åbn database','ArrowUpRight',()=>route('/',{db:db.id})))),
 teamPanel,
 h('div','split',h('section','panel pad',h('h2','', 'Giv personlig adgang'),h('div','search',icon('Search'),search),notice,results),
 h('section','panel pad',h('h2','', 'Personlige tildelinger'),people)))
 root.append(h('p','muted grant-note','Administratorer i Mercantec Auth beholder mindst læseadgang til alle databaser og fuld adgang til DEV.'))
 function drawTeams(){
  const open=(team,preselect)=>route('/admin',{view:'teams',team,db:preselect?db.id:null})
  const picker=select([['','Vælg et team'],...available.map(t=>[t.id,t.name])],'','Vælg et eksisterende team')
  const add=button('Giv direkte adgang','Users',()=>open(picker.value,true))
  add.disabled=true
  picker.onchange=()=>{add.disabled=!picker.value}
  teamPanel.replaceChildren(
   h('div','line',h('h2','','Teamadgang',h('span','count',new Set(assignedTeams.map(t=>t.id)).size)),
    h('div','actions team-assign-controls',available.length>0&&[picker,add],button('Nyt team','Plus',()=>open('new',true)))),
   h('p','muted',assignedTeams.length?'Det højeste niveau fra projekter, teams og personlige tildelinger gælder.':'Intet team har adgang til denne database endnu.'),
   ...assignedTeams.map(t=>h('div','person',h('span','avatar',icon('Users',17)),
    h('div','name',button(t.name,null,()=>open(t.id),'textlink'),h('small','muted',t.members.length+(t.members.length===1?' medlem':' medlemmer'),t.project?' · Projekt '+t.project.name:' · Direkte')),
    h('div','actions',right({canEdit:t.level==='edit',access:levels[t.level]}),
     t.project?button('Rediger projekt','Pencil',()=>route('/',{view:'projects',project:t.project.id,edit:'1'}),'quiet','Rediger projektet '+t.project.name):
      button('Rediger team','Pencil',()=>open(t.id),'quiet','Rediger teamet '+t.name)))),
   personal.length>0&&h('h3','','Personlig adgang gennem projekter'),
   ...Array.from(new Map(personal.map(a=>[a.projectId,a.name])),([id,name])=>{
    const n=personal.filter(a=>a.projectId===id).length
    return h('div','person',icon('Folder',17),h('div','name',name,h('small','muted',n+(n===1?' bruger':' brugere'))),
     button('Vis projekt','ChevronRight',()=>route('/',{view:'projects',project:id}),'quiet','Vis '+name))
   })
  )
 }
 function action(...args){
  const b=button(...args)
  b.disabled=busy||!ready
  return b
 }
 async function save(user,level){
  if(busy||!ready)return false
  const id=user.id||user.userId,self=id===me.sub
  // Administrators inherit read access even without an explicit assignment.
  const grant=!!level&&!(self&&level==='read')
  busy=true
  try{
   await api('/api/grants',{databaseId:db.id,userId:id,grant,accessLevel:grant?level:undefined})
   const assigned=grants.find(g=>g.userId===id)
   if(!grant)grants=grants.filter(g=>g.userId!==id)
   else if(assigned)assigned.accessLevel=level
   else grants.push({...user,userId:id,accessLevel:level})
   if(self){
    db.canEdit=level==='edit'||inherited(id).some(x=>x.accessLevel==='edit')
    db.access=levels[db.canEdit?'edit':'read']
   }
   toast(level?'Adgang gemt · '+levels[level]:'Adgang fjernet')
  }finally{busy=false}
  draw()
 }
 function chooseLevel(user,current){
  const self=user.userId===me.sub
  const choices=h('fieldset','access-options',h('legend','sr','Adgangsniveau'))
  for(const [key,title] of Object.entries(levels)){
   const edit=key==='edit'
   if(edit&&!db.supportsEdit)continue
   const description=!edit?'Se og eksportér data, og kør læseforespørgsler i SQL.':
    'Tilføj, ret, slet og importér rækker.'+(db.canDdl?' Databasens struktur kan også ændres.':' Databasens struktur er låst.')
   choices.append(h('label','access-option',
    h('input',{type:'radio',name:'level',value:key,checked:key===(current||'read'),required:true,'aria-label':title,'aria-describedby':'level-'+key}),
    h('span','',h('strong','',title),h('span',{id:'level-'+key,class:'muted'},description)),icon(edit?'Pencil':'LockKeyhole')))
  }
  const {confirm}=dialog(self?'Min adgang':current?'Skift adgangsniveau':'Giv adgang',[
   h('p','',h('strong','',recipient(user)),' · ',friendly(db)),choices,
   teamLine(inherited(user.userId||user.id)),
   inherited(user.userId||user.id).some(s=>s.accessLevel==='edit')&&h('p','warning','Brugeren kan stadig redigere via et team eller projekt, selv med en personlig læseadgang.')
  ],form=>save(user,form.elements.level.value),current?'Gem ændring':'Giv adgang')
  if(current){
   confirm.disabled=true
   choices.onchange=e=>confirm.disabled=e.target.value===current
   choices.querySelector(':checked')?.focus()
  }
 }
 function recipient(user){
  return user.displayName&&user.email&&user.displayName!==user.email?
   user.displayName+' ('+user.email+')':user.displayName||user.email||user.userId||user.id
 }
 function row(user,searchResult){
  const id=user.id||user.userId,name=user.displayName||user.email||id
  const current=grants.find(g=>g.userId===id)?.accessLevel
  const sources=inherited(id)
  const remaining=sources.length?' Adgang via '+sources.map(s=>s.name+(s.projectName?' i '+s.projectName:'')).join(', ')+' bevares.':''
  const remove=()=>confirmAction('Fjern adgang?',recipient(user)+' mister sin særskilte adgang til '+friendly(db)+'.'+remaining,()=>save(user,null),'Fjern')
  return h('div','person',h('span','avatar',initial(name)),h('div','name',name,h('small','muted',user.email),teamLine(sources)),
   h('div','actions',
    current?right({canEdit:current==='edit',access:levels[current]}):action('Giv adgang','UserPlus',()=>chooseLevel(user),'','Giv adgang til '+name),
    !searchResult&&db.supportsEdit&&action('Skift','Pencil',()=>chooseLevel(user,current),'quiet','Skift adgangsniveau for '+name),
    !searchResult&&action('Fjern','X',remove,'quiet remove','Fjern adgang for '+name)))
 }
 function draw(){
  const ownLevel=grants.find(g=>g.userId===me.sub)?.accessLevel||'read'
  own.replaceChildren(h('span','muted','Min adgang'),right(db))
  if(db.supportsEdit&&!db.canDdl)own.append(action('Skift','Pencil',()=>chooseLevel({userId:me.sub,displayName:me.name},ownLevel),'quiet','Skift min adgang'))
  const via=teamLine(inherited(me.sub))
  if(via)own.append(via)
  if(!ready)return
  const others=grants.filter(g=>g.userId!==me.sub)
  people.replaceChildren(...(others.length?others.map(u=>row(u,false)):[empty('Ingen tildelinger','Søg efter en bruger for at dele denne database.')]))
  results.replaceChildren(...matches.map(u=>row(u,true)))
 }
 async function load(){
  try{
   const [direct,list,projects]=await Promise.all([api('/api/grants'),api('/api/teams'),api('/api/projects')])
   grants=direct.filter(g=>g.databaseId===db.id)
   const all=list.map(t=>({...t,level:t.databases.find(d=>d.databaseId===db.id)?.accessLevel}))
   assignedTeams=projects.flatMap(project=>project.access.filter(a=>a.databaseId===db.id).flatMap(a=>{
    const team=list.find(t=>t.id===a.teamId)
    return team?[{...team,level:a.accessLevel,project}]:[]
   })).concat(all.filter(t=>t.level))
   available=all.filter(t=>!t.level)
   ready=true;drawTeams();draw()
  }catch(e){teamPanel.replaceChildren(failed(e,load));people.replaceChildren(failed(e,load))}
 }
 search.oninput=()=>{
  const text=search.value.trim()
  directoryRequest?.abort();clearTimeout(catTimer);matches=[];results.replaceChildren()
  if(text.length<2){notice.textContent='Skriv mindst to tegn.';return}
  notice.textContent='Søger…'
  const ctrl=directoryRequest=new AbortController()
  catTimer=setTimeout(async()=>{
   try{matches=await api('/api/users?q='+encodeURIComponent(text),undefined,ctrl.signal)
    if(ctrl.signal.aborted)return
    notice.textContent=matches.length?'':'Ingen brugere fundet.';draw()
   }catch(e){if(!ctrl.signal.aborted)notice.textContent=e.message}
  },260)
 }
 draw();load()
}
async function refreshMe(){me=await api('/api/me')}
async function start(){
 try{await refreshMe();render()}
 catch(e){root.replaceChildren(failed(e,start))}
}
addEventListener('popstate',event=>{
 const next=event.state?.index??0
 if(restoring){restoring=false;return}
 if(next!==index&&(!canLeaveDialog()||!canLeave())){
  restoring=true
  history.go(index-next)
  return
 }
 index=next
 render()
})
addEventListener('pageshow',e=>{if(e.persisted)location.reload()})
start()
