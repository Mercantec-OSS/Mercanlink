import './projects.css'
import {projectPeople} from './projectPeople.js'
import {h, api, icon, input, select, field, button, toast, loading, failed, empty, friendly, badge, right, dialog, num} from './common.js'
import {projectLinks} from './links.js'

const levels={none:'Ingen adgang',read:'Kun læsning',edit:'Redigering'}
const byName=(a,b)=>a.name.localeCompare(b.name,'da',{numeric:true})
const searchBox=term=>h('div','search',icon('Search'),term)
const total=n=>h('span','count',num(n))
const pair=(teamId,databaseId)=>teamId+':'+databaseId
const accessMap=p=>new Map(p.access.map(a=>[pair(a.teamId,a.databaseId),a.accessLevel]))
const note='Det højeste niveau fra projekter, teams og personlige tildelinger gælder.'

export function projects(root,{me,params,route,refreshMe}){
 const controller=new AbortController(),{signal}=controller
 const catalog=new Map(me.databases.map(d=>[d.id,d]))
 const dbName=id=>catalog.has(id)?friendly(catalog.get(id)):id
 const selected=params.get('project'),db=params.get('db'),team=params.get('team')
 let dirty=false,saving=false,query=params.get('q')||''
 const show=(project,edit=false)=>route('/',{view:'projects',project,edit:edit?'1':undefined,db,team,q:query})
 const back=()=>show()
 const cleanup=()=>controller.abort()
 cleanup.canLeave=()=>!saving&&(!dirty||window.confirm('Forlad projektet uden at gemme ændringerne?'))
 window.addEventListener('beforeunload',event=>{
  if(dirty||saving){event.preventDefault();event.returnValue=true}
 },{signal})

 async function load(){
  root.replaceChildren(loading())
  try{
   const list=await api('/api/projects',undefined,signal)
   if(signal.aborted)return
   root.replaceChildren()
   if(!selected)return overview(list)
   const project=list.find(p=>p.id===selected)
   if(!project&&!(me.admin&&selected==='new')){
    root.append(empty('Projektet er ikke tilgængeligt','Det kan være slettet, eller din adgang kan være ændret.',button('Alle projekter','ArrowLeft',back)))
   }else if(me.admin&&(selected==='new'||params.get('edit')==='1')){
    root.append(loading())
    const teams=await api('/api/teams',undefined,signal)
    if(signal.aborted)return
    root.replaceChildren()
    editor(project||{id:null,version:0,name:'',description:'',teams:[],databaseIds:[],access:[],links:[]},teams)
   }else detail(project)
  }catch(e){if(!signal.aborted)root.replaceChildren(failed(e,load))}
 }

 function overview(list){
  const search=input('Søg i projekter, teams, databaser og links',query,{type:'search'})
  const count=total(list.length)
  const rows=h('div','panel project-list')
  const clear=()=>route('/',{view:'projects'})
  const create=()=>show('new')
  const tools=h('div','actions project-tools',searchBox(search))
  if(db)tools.append(button(dbName(db),'X',()=>route('/',{view:'projects',team,q:query}),'','Fjern databasefilter'))
  if(team){
   const name=list.flatMap(p=>p.teams).find(t=>t.id===team)?.name||'Team'
   tools.append(button(name,'X',()=>route('/',{view:'projects',db,q:query}),'','Fjern teamfilter'))
  }
  root.append(h('section','headline',h('div','',h('h1','','Projekter',count),
   h('p','muted','Find databaser, teams og links til dit projekt.')),
   me.admin&&button('Nyt projekt','Plus',create,'primary')))
  if(!list.length&&!db&&!team){
   root.append(h('div','panel',me.admin?empty('Opret dit første projekt','Saml databaser og links, og vælg, hvilke teams der skal have adgang.',button('Opret projekt','Folder',create)):
    empty('Ingen projekter endnu','Projekter vises her, når du får adgang.',button('Find et team','Users',()=>route('/',{view:'teams'})))))
   return
  }
  const entries=list.sort(byName).map(p=>{
   const teams=p.teams.map(t=>t.name)
   const databases=p.databaseIds.map(dbName)
   const words=[p.name,p.description,...teams,...databases,...p.databaseIds.flatMap(id=>{
    const d=catalog.get(id)
    return [id,d?.database,d?.host,d?.port]
   }),...p.links.flatMap(l=>[l.kind,l.name,l.url])].join(' ').toLowerCase()
   const row=button('',null,()=>show(p.id),'project-entry','Åbn '+p.name)
   const names=(label,items,symbol)=>h('span','project-names',icon(symbol,15),
    h('span','sr',label+' '),h('span',{title:items.join(', ')},items.length?items.join(', '):'–'))
   row.append(h('span','dbicon',icon('Folder',20)),
    h('span','project-title',h('strong','',p.name),p.description&&h('small','muted',p.description)),
    names('Teams',teams,'Users'),names('Databaser',databases,'Database'),
    h('span','project-links-count',icon('Link2',16),num(p.links.length),h('span','sr',' links')),icon('ChevronRight'))
   return {p,words,row}
  })
  const header=h('div',{class:'project-columns','aria-hidden':'true'},h('span','','Projekt'),h('span','','Teams'),h('span','','Databaser'),h('span','','Links'))
  function draw(){
   query=search.value
   const term=query.trim().toLowerCase()
   const matches=entries.filter(({p,words})=>(!db||p.databaseIds.includes(db))&&(!team||p.teams.some(t=>t.id===team))&&words.includes(term))
   count.textContent=num(matches.length)
   rows.replaceChildren(header,...matches.map(m=>m.row))
   if(!matches.length)rows.replaceChildren(empty('Ingen match','Skift filter, eller prøv en anden søgning.',button('Nulstil filtre','RotateCw',clear)))
  }
  search.oninput=draw
  root.append(tools,rows)
  draw()
 }

 function detail(p){
  const databases=h('section','panel pad',h('h2','','Databaser',total(p.databaseIds.length)))
  if(!p.databaseIds.length)databases.append(h('p','muted',me.admin?'Ingen tilknyttede databaser.':'Du har ingen tilgængelige databaser i projektet.'))
  for(const id of p.databaseIds){
   const d=catalog.get(id)
   if(!d){databases.append(h('div','project-db',icon('CircleAlert'),h('div','name',id,h('small','warning','Utilgængelig database'))));continue}
   const open=button('',null,()=>route('/',{db:id}),'project-db','Åbn '+dbName(id))
   open.append(badge(d),h('span','name',h('strong','',dbName(id)),h('small','muted',d.database,' · ',d.host,':',d.port)),right(d),icon('ChevronRight',16))
   databases.append(open)
  }
  root.append(button('Projekter','ArrowLeft',back,'quiet project-back'),
   h('section','headline project-heading',h('div','',h('h1','',p.name),p.description&&h('p','muted',p.description)),
    me.admin&&button('Rediger projekt','Pencil',()=>show(p.id,true),'primary')),
   h('div','split project-panels',databases,h('section','panel pad',h('h2','','Projektlinks',total(p.links.length)),projectLinks(p.links))),
   h('section','panel pad project-access',h('h2','','Teams og adgang',total(p.teams.length)),
    h('p','muted','Her ser du adgangen gennem dette projekt. '+note),
    matrix(p.teams,p.databaseIds,accessMap(p))))
  if(me.admin)root.append(projectPeople(p,{me,route,refreshMe,signal,reload:()=>show(p.id)}))
 }

 function matrix(teams,ids,grants,onChange,previous=grants){
  if(!teams.length)return h('p','muted',onChange?'Vælg teams og databaser for at tildele adgang.':me.admin?'Ingen tilknyttede teams.':'Du er ikke medlem af et team i projektet.')
  const teamLabel=t=>me.admin&&!onChange?button(t.name,null,()=>route('/admin',{view:'teams',team:t.id}),'textlink'):h('strong','',t.name)
  if(!ids.length)return h('div','actions',teams.map(t=>teamLabel(t)),onChange&&h('span','muted','Vælg databaser for at tildele adgang.'))
  function cell(t,id){
   const key=pair(t.id,id)
   const level=grants.get(key)||'none'
   const d=catalog.get(id)
   const choices=Object.entries(levels).filter(([value])=>value==='none'||
    (value==='read'?d||previous.has(key):d?d.supportsEdit:previous.get(key)==='edit'))
   const control=onChange?select(choices,level,'Adgang for '+t.name+' til '+dbName(id),value=>{
    grants.set(key,value)
    onChange()
   }):level==='none'?h('span','muted',levels.none):right({canEdit:level==='edit',access:levels[level]})
   return h('td',{'data-label':dbName(id)},control)
  }
  return h('div','scroll project-matrix',h('table',{'aria-label':'Projektadgang pr. team og database'},
   h('thead','',h('tr','',h('th',{scope:'col'},'Team'),ids.map(id=>h('th',{scope:'col'},dbName(id))))),
   h('tbody','',teams.map(t=>h('tr','',h('th',{scope:'row'},teamLabel(t)),ids.map(id=>cell(t,id)))))))
 }

 function editor(p,available){
  const create=!p.id
  const teamMap=new Map([...p.teams,...available].map(t=>[t.id,t]))
  const initialTeams=p.teams.map(t=>t.id)
  const teamIds=new Set(initialTeams),databaseIds=new Set(p.databaseIds)
  const teamName=id=>teamMap.get(id).name
  const links=p.links.map(link=>({...link}))
  const old=accessMap(p),grants=new Map(old)
  if(create&&teamMap.has(team))teamIds.add(team)
  if(create&&catalog.has(db))databaseIds.add(db)
  const initialSelection=[...teamIds],initialDbs=[...databaseIds]
  const initialAccess=create&&teamIds.size&&databaseIds.size?new Map([[pair(team,db),'read']]):old
  const name=input('Projektets navn',p.name,{'aria-label':'Projektnavn',maxlength:80,required:true})
  const description=h('textarea',{placeholder:'Hvad går projektet ud på?',maxlength:1000,rows:3,value:p.description||''})
  const status=h('span',{class:'muted',role:'status'})
  const conflict=h('div','project-conflict')
  const access=h('div','project-controls')
  const linkCount=total(links.length)
  const cancel=()=>show(p.id||undefined)
  const save=button(create?'Opret projekt':'Gem ændringer','Check',review,'primary')
  const changed=(set,ids)=>set.size!==ids.length||ids.some(id=>!set.has(id))
  const selectedTeams=()=>[...teamIds].map(id=>teamMap.get(id))
  function permissions(){
   const active=[]
   for(const teamId of teamIds)for(const databaseId of databaseIds){
    const accessLevel=grants.get(pair(teamId,databaseId))
    if(accessLevel&&accessLevel!=='none')active.push({teamId,databaseId,accessLevel})
   }
   return active
  }
  function update(){
   const active=permissions()
   dirty=name.value.trim()!==p.name||description.value.trim()!==(p.description||'')||
    changed(teamIds,initialSelection)||changed(databaseIds,initialDbs)||JSON.stringify(links)!==JSON.stringify(p.links)||
    active.length!==initialAccess.size||active.some(a=>initialAccess.get(pair(a.teamId,a.databaseId))!==a.accessLevel)
   save.disabled=!dirty||!name.value.trim()||!!conflict.childElementCount
   linkCount.textContent=num(links.length)
   status.textContent=!name.value.trim()?'Angiv et projektnavn.':dirty?'Ugemte ændringer':'Alle ændringer er gemt'
  }
  function drawMatrix(){
   // An omitted grant on an existing pair means no access. Keep that choice
   // when an administrator temporarily unchecks and rechecks either side.
   for(const teamId of teamIds)for(const databaseId of databaseIds){
    const key=pair(teamId,databaseId)
    if(grants.has(key))continue
    const existing=initialTeams.includes(teamId)&&p.databaseIds.includes(databaseId)
    grants.set(key,existing||!catalog.has(databaseId)?'none':'read')
   }
   access.replaceChildren(matrix(selectedTeams(),[...databaseIds],grants,update,old))
   update()
  }

  function picker(isTeam){
   const chosen=isTeam?teamIds:databaseIds
   const label=isTeam?'Teams':'Databaser'
   const catalogue=isTeam?teamMap:catalog
   const counter=total(chosen.size)
   const search=input('Søg i '+label.toLowerCase(),'',{type:'search'})
   const list=h('div',{class:'project-options',role:'group','aria-label':label})
   const ids=[...new Set([...chosen,...catalogue.keys()])]
   const options=ids.map(id=>{
    const item=catalogue.get(id)
    const title=isTeam?teamName(id):dbName(id)
    const description=isTeam?item.members&&item.members.length+' '+(item.members.length===1?'medlem':'medlemmer'):
     item?item.database+' · '+item.port:'Utilgængelig database'
    const checkbox=h('input',{type:'checkbox',checked:chosen.has(id),'aria-label':title})
    checkbox.onchange=()=>{
     if(checkbox.checked)chosen.add(id)
     else chosen.delete(id)
     counter.textContent=num(chosen.size)
     drawMatrix()
    }
    const row=h('label','project-option',checkbox,h('span','name',h('strong','',title),
     (!isTeam||item.members)&&h('small',item?'muted':'warning',description)))
    list.append(row)
    return {row,words:[title,description,item?.host].join(' ').toLowerCase()}
   })
   if(!ids.length)list.append(h('p','muted',isTeam?'Der er ingen teams endnu.':'Der er ingen databaser endnu.'))
   const noMatch=h('p',{class:'muted',hidden:true},'Ingen match.')
   list.append(noMatch)
   search.oninput=()=>{
    const q=search.value.toLowerCase().trim()
    for(const o of options)o.row.hidden=!o.words.includes(q)
    noMatch.hidden=options.some(o=>!o.row.hidden)
   }
   return h('section','panel pad',h('h2','',label,counter),ids.length>6&&searchBox(search),list)
  }

  root.append(button(create?'Projekter':'Tilbage til projekt','ArrowLeft',cancel,'quiet project-back'),
   h('section','headline project-heading',h('h1','',create?'Nyt projekt':p.name),
    !create&&button('Slet projekt','Trash2',remove,'quiet remove')),
   conflict,
   h('div','split project-panels',
    h('section','panel pad',field('Projektnavn',name),field('Beskrivelse (valgfri)',description)),
    h('section','panel pad',h('h2','','Projektlinks',linkCount),projectLinks(links,update))),
   h('div','split project-panels',picker(true),picker(false)),
   h('section','panel pad project-access',h('h2','','Adgang pr. team'),
    h('p','muted','Nye kombinationer starter med læseadgang. Vælg Ingen adgang for at bevare tilknytningen uden at give databaseadgang. '+note),access),
   h('div','line project-save',status,h('div','actions',button('Annuller',null,cancel,'quiet'),save)))
  name.oninput=description.oninput=update
  drawMatrix()
  if(create)name.focus()

  async function commit(deleting,data){
   saving=true
   try{
    const saved=await api(deleting?'/api/projects/'+p.id+'/delete':'/api/projects',data,signal)
    dirty=false
    let message=deleting?'Projektet er slettet':create?'Projektet er oprettet':'Projektet er gemt'
    try{await refreshMe()}catch{message+='. Genindlæs siden for at opdatere din adgang.'}
    if(signal.aborted)return
    saving=false
    toast(message)
    show(deleting?undefined:saved.id)
   }catch(e){
    if(e.status===409||e.status===404){
     save.disabled=true
     conflict.replaceChildren(h('p','warning',e.message),button('Hent seneste','RotateCw',cancel))
    }
    throw e
   }finally{saving=false}
  }
  function review(){
   const data={id:p.id,version:p.version,name:name.value.trim(),description:description.value.trim(),
    teamIds:[...teamIds],databaseIds:[...databaseIds],access:permissions(),links}
   const newer=accessMap(data)
   const changes=[...p.access.filter(a=>!newer.has(pair(a.teamId,a.databaseId))),
    ...data.access.filter(a=>a.accessLevel!==old.get(pair(a.teamId,a.databaseId)))]
   const summary=[h('p','',h('strong','',data.name),' gemmes med '+teamIds.size+' team'+(teamIds.size===1?'':'s')+
    ', '+databaseIds.size+' database'+(databaseIds.size===1?'':'r')+' og '+links.length+(links.length===1?' link.':' links.'))]
   const attached=[...data.teamIds.filter(id=>!initialTeams.includes(id)).map(teamName),...data.databaseIds.filter(id=>!p.databaseIds.includes(id)).map(dbName)]
   const detached=[...initialTeams.filter(id=>!teamIds.has(id)).map(teamName),...p.databaseIds.filter(id=>!databaseIds.has(id)).map(dbName)]
   if(attached.length)summary.push(h('p','',h('strong','','Tilknyttes '),attached.join(', ')))
   if(detached.length)summary.push(h('p','',h('strong','','Frakobles '),detached.join(', ')))
   if(attached.length||links.length||data.description)summary.push(h('p','muted',
    'Personligt inviterede, tilknyttede teams og brugere med adgang til mindst én af databaserne kan se projektets beskrivelse og links.'))
   const lost=(me.projectAssignments||[]).filter(a=>a.projectId===p.id&&!databaseIds.has(a.databaseId))
   const affected=new Set(lost.map(a=>a.userId)).size
   if(affected)summary.push(h('p','warning','Personlige tildelinger fjernes også på de frakoblede databaser. Det berører '+
    affected+(affected===1?' person.':' personer.')))
   if(changes.length){
    summary.push(h('h3','','Ændringer i projektadgang'),h('div','project-review',changes.map(({teamId,databaseId})=>{
     const key=pair(teamId,databaseId)
     return h('div','',h('strong','',teamName(teamId),' · ',dbName(databaseId)),
      h('span','muted',levels[old.get(key)||'none'],' → ',h('strong','',levels[newer.get(key)||'none'])))
    })))
    const editors=changes.filter(a=>newer.get(pair(a.teamId,a.databaseId))==='edit')
    if(editors.length)summary.push(h('p','warning',
     'Redigering giver alle teammedlemmer mulighed for at tilføje, ændre, slette og importere data.',
     editors.some(a=>catalog.get(a.databaseId)?.canDdl)&&' I DEV kan de også ændre databasestrukturen.'))
    summary.push(h('p','muted','Andre adgange bevares. '+note))
   }else if(!lost.length)summary.push(h('p','muted','Projektet ændrer ingen databaseadgange.'))
   dialog(create?'Opret projekt?':'Gem ændringer?',summary,()=>commit(false,data),create?'Opret projekt':'Gem ændringer')
  }
  function remove(){
   dialog('Slet projekt?',[h('p','',h('strong','',p.name),' og projektets links slettes. Personlige invitationer og teamadgang gennem projektet fjernes.'),
    h('p','muted','Databaser, teams og adgang fra andre projekter, teams og personlige tildelinger bevares.'),
    dirty&&h('p','warning','Ugemte ændringer går tabt.')],()=>commit(true,{version:p.version}),'Slet projekt',true)
  }
 }
 load()
 return cleanup
}
