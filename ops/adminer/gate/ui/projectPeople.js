import './projectPeople.css'
import {h, $, api, icon, input, select, field, button, toast, friendly, right, dialog, num, loading, failed} from './common.js'
import {teamScope} from './join.js'

const levels={none:'Ingen adgang',read:'Kun læsning',edit:'Redigering'}
const person=u=>u.displayName||u.email||u.id
const identity=u=>h('div','name',h('strong','',person(u)),
 u.email&&u.email!==person(u)&&h('small','muted',u.email),
 u.isDisabled&&h('small','warning','Inaktiv bruger'))
const searchBox=term=>h('div','search',icon('Search'),term)

// Keep the directory query and the selection local to the current invitation.
function directory(multiple,changed){
 const picked=new Map()
 const term=input('Søg efter navn eller e-mail','',{type:'search'})
 const search=searchBox(term)
 const intro='Skriv mindst to tegn for at søge i Mercantec Auth.'
 const status=h('small',{class:'muted',role:'status'},intro)
 const selected=h('div','pp-selected')
 const results=h('div','pp-results')
 const node=h('div','stack pp-directory',h('strong','',multiple?'Medlemmer (valgfrit)':'Bruger'),selected,search,status,results)
 let timer,lookup
 function stop(){
  clearTimeout(timer)
  lookup?.abort()
 }
 function change(u,add){
  stop()
  if(add)picked.set(u.id,u)
  else picked.delete(u.id)
  term.value=''
  results.replaceChildren()
  status.textContent=intro
  status.hidden=search.hidden=!multiple&&!!picked.size
  selected.replaceChildren(...[...picked.values()].map(item=>h('div','person',identity(item),
   button(multiple?'Fjern':'Skift','X',()=>change(item,false),'quiet',(multiple?'Fjern ':'Skift ')+person(item)))))
  changed()
  if(!search.hidden)term.focus()
  else selected.querySelector('button').focus()
 }
 term.onkeydown=e=>{if(e.key==='Enter')e.preventDefault()}
 term.oninput=()=>{
  stop()
  results.replaceChildren()
  const q=term.value.trim()
  if(q.length<2){status.textContent=intro;return}
  const request=lookup=new AbortController()
  status.textContent='Søger i Mercantec Auth…'
  timer=setTimeout(async()=>{
   try{
    const users=await api('/api/users?q='+encodeURIComponent(q),undefined,request.signal)
    if(request.signal.aborted||!node.isConnected)return
    status.textContent=users.length?'Resultater fra Mercantec Auth':'Ingen brugere fundet.'
    const label=multiple?'Tilføj':'Vælg'
    results.replaceChildren(...users.map(u=>h('div','person',identity(u),
     picked.has(u.id)?h('span','badge',icon('Check',14),'Tilføjet'):
      button(label,multiple?'Plus':'Check',()=>change(u,true),'',label+' '+person(u)))))
   }catch(e){if(!request.signal.aborted)status.textContent=e.message}
  },260)
 }
 return {node,picked,stop}
}

export function projectPeople(p,{me,refreshMe,signal,reload}){
 const panel=h('section','panel pad project-people')
 if(!me.admin){panel.hidden=true;return panel}
 const url='/api/projects/'+encodeURIComponent(p.id)+'/people'
 const catalog=new Map(me.databases.map(d=>[d.id,d]))
 const dbName=id=>catalog.has(id)?friendly(catalog.get(id)):id
 const live=()=>!signal.aborted&&panel.isConnected
 const refresh=()=>button('Genindlæs projekt','RotateCw',()=>{$('dialog').close();return reload()})
 const projectLabel=()=>h('div','pp-context',icon('Folder',17),h('strong','',p.name))
 const explanation='Tildelingen gælder med det samme. Der sendes ingen e-mail.'
 const retained='Adgang fra andre projekter, teams og direkte databasetildelinger bevares.'
 let people,teams

 async function load(){
  panel.replaceChildren(loading())
  try{
   const data=await api(url,undefined,signal)
   if(!live())return
   if(data.version!==p.version){
    panel.replaceChildren(h('p','warning','Projektet er ændret. Hent de nyeste oplysninger, før du ændrer adgangen.'),refresh())
    return
   }
   people=data.people.sort((a,b)=>person(a).localeCompare(person(b),'da',{numeric:true}))
   teams=data.teams
   render()
  }catch(e){
   if(!live())return
   if(e.status===404||e.status===409)panel.replaceChildren(h('p','warning',e.message),refresh())
   else panel.replaceChildren(failed(e,load))
  }
 }

 function render(){
  const search=input('Find en person i projektet','',{type:'search'})
  const list=h('div','pp-people')
  const count=h('span','count',num(people.length))
  panel.replaceChildren(h('div','line',h('h2','','Personlig adgang',count),
   h('div','actions',button('Nyt team','Users',()=>editor('create-team')),button('Inviter bruger','UserPlus',()=>editor('invite'),'primary'))),
   h('p','muted',people.length?'Her ser du personlige tildelinger i projektet. Det højeste niveau fra alle tildelinger gælder.':
    'Ingen har personlig adgang endnu. Du kan invitere en bruger direkte til projektet eller til et tilknyttet team.'))
  if(people.length>6)panel.append(searchBox(search))
  if(people.length)panel.append(list)
  function draw(){
   const q=search.value.toLowerCase().trim()
   const visible=people.filter(u=>[person(u),u.email].join(' ').toLowerCase().includes(q))
   count.textContent=num(visible.length)
   list.replaceChildren(...visible.map(u=>{
    const description=u.databases.map(a=>dbName(a.databaseId)+' · '+levels[a.accessLevel]).join(', ')
    const name=identity(u),self=u.id===me.sub
    if(self)name.append(h('small','muted','Dig'))
    name.append(h('small','muted',description||'Kun projekt og links'))
    const initials=person(u).trim().split(/\s+/).slice(0,2).map(s=>s[0]).join('').toUpperCase()
    return h('div','person',h('span','avatar',initials),name,h('div','actions',
     !self&&!u.isDisabled&&button('Rediger','Pencil',()=>editor('update',u),'quiet','Rediger adgang for '+person(u)),
     button('Fjern','X',()=>remove(u),'quiet remove','Fjern adgang for '+person(u))))
   }))
   if(!visible.length)list.append(h('p','muted','Ingen personer matcher søgningen.'))
  }
  search.oninput=draw
  draw()
 }

 function grantLine(id,level,old){
  return h('div','pp-grant',h('div','name',dbName(id),!catalog.has(id)&&h('small','warning','Utilgængelig database')),
   h('div','actions',old&&old!==level&&h('span','muted',levels[old],' → '),
    level==='none'?h('span','badge',levels.none):right({canEdit:level==='edit',access:levels[level]})))
 }

 function editor(action,member){
  const create=action==='create-team',invite=action==='invite'
  const title=create?'Nyt team':invite?'Inviter bruger':'Rediger personlig adgang'
  const name=input('Fx H1 software','',{'aria-label':'Teamnavn',maxlength:80,required:true})
  const picker=!member&&directory(create,update)
  const destination=select([['','Kun dette projekt'],...teams.map(t=>[t.id,'Team · '+t.name])],'','Giv adgang via',update)
  const existing=new Map(member?.databases.map(d=>[d.databaseId,d.accessLevel])||[])
  const choices=new Map()
  const personal=h('section','pp-levels',h('h3','','Databaseadgang i projektet'))
  for(const id of p.databaseIds){
   const db=catalog.get(id)
   const old=existing.get(id)
   const allowed=Object.entries(levels).filter(([level])=>level==='none'||
    (level==='read'?db||old:db?db.supportsEdit:old==='edit'))
   const choice=select(allowed,old||(!member&&db?'read':'none'),'Adgang til '+dbName(id),update)
   choice.disabled=allowed.length===1
   choices.set(id,choice)
   personal.append(h('div','pp-grant',h('div','name',dbName(id),!db&&h('small','warning','Utilgængelig database')),choice))
  }
  personal.append(h('p','muted','Selv uden databaseadgang kan '+(create?'teamet':'brugeren')+' se projektet og dets links.'))
  const scope=h('div','pp-scope-preview')
  const warning=h('p',{class:'warning',role:'status'})
  const content=h('div','stack pp-dialog',projectLabel(),
   create&&field('Teamnavn',name),member?identity(member):picker.node,
   invite&&teams.length>0&&field('Giv adgang via',destination),personal,scope,warning,
   h('small','muted',member?retained:explanation))
  const selected=()=>member||picker.picked.values().next().value
  const target=()=>invite&&teams.find(t=>t.id===destination.value)
  const databases=()=>[...choices].filter(([,select])=>select.value!=='none').map(([databaseId,select])=>({databaseId,accessLevel:select.value}))
  let submit,canReview
  function update(){
   const team=target(),user=selected()
   personal.hidden=!!team
   scope.replaceChildren()
   if(team)scope.append(teamScope(team,me))
   let problem=''
   if(invite&&user){
    if(team&&team.memberIds.includes(user.id))problem='Brugeren er allerede medlem af teamet.'
    if(!team&&people.some(u=>u.id===user.id))problem='Brugeren har allerede personlig adgang. Vælg et team, eller rediger den eksisterende tildeling på projektsiden.'
   }
   warning.textContent=problem
   const same=member&&[...choices].every(([id,s])=>s.value===(existing.get(id)||'none'))
   canReview=!problem&&!same&&(create?!!name.value.trim():!!user)
   submit.disabled=!canReview
  }
  function open(){
   const {confirm}=dialog(title,content,()=>{
    if(!canReview)return false
    picker&&picker.stop()
    review()
    return false
   },'Gennemgå adgang')
   submit=confirm
   update()
   if(invite&&selected())(teams.length?destination:confirm).focus()
  }
  function review(){
   const team=target(),user=selected()
   const grants=databases()
   const data=create?{action,name:name.value.trim(),memberIds:[...picker.picked.keys()],databases:grants}:
    team?{action:'invite-team',userId:user.id,teamId:team.id,revision:team.revision}:
    {action,userId:user.id,databases:grants}
   const summary=[projectLabel()]
   if(create){
    summary.push(h('p','','Det nye team ',h('strong','',data.name),' oprettes og tilknyttes projektet.'),
     h('strong','','Medlemmer',h('span','count',num(picker.picked.size))),[...picker.picked.values()].map(identity))
   }else summary.push(identity(user))
   if(team)summary.push(h('p','','Brugeren bliver medlem af ',h('strong','',team.name),'.'),teamScope(team,me))
   else summary.push(h('section','pp-levels',h('h3','',create?'Teamets adgang':'Personlig adgang i projektet'),
    [...choices].map(([id,s])=>grantLine(id,s.value,member&&(existing.get(id)||'none'))),
    !grants.length&&h('p','muted','Tildelingen giver kun adgang til projektet og dets links.')))
   const all=team?[...team.databases,...team.projects.flatMap(x=>x.databases)]:grants
   const ids=new Set(grants.map(a=>a.databaseId))
   const related=team?[]:(me.projects||[]).filter(x=>x.id!==p.id&&x.databaseIds.some(id=>ids.has(id)))
   if(related.length)summary.push(h('p','muted','Via fælles databaser kan '+(create?'teamet':'brugeren')+
    ' også se beskrivelser og links i ',h('strong','',related.map(x=>x.name).join(', ')),'.'))
   const edits=all.filter(a=>a.accessLevel==='edit')
   if(edits.length)summary.push(h('p','warning','Redigering giver adgang til at tilføje, ændre, slette og importere data.',
    !team&&edits.some(a=>catalog.get(a.databaseId)?.canDdl)&&' I DEV kan databasestrukturen også ændres.'))
   summary.push(h('p','muted',member?retained:explanation))
   const label=create?'Opret team':member?'Gem ændringer':team?'Føj til team':'Giv adgang'
   const message=create?'Teamet er oprettet og tilknyttet.':team?'Brugeren er føjet til teamet.':'Personlig adgang er gemt.'
   confirmAction(label+'?',summary,data,label,message,open)
  }
  if(picker){
   const stop=()=>{picker.stop();signal.removeEventListener('abort',stop)}
   $('dialog').addEventListener('close',stop,{once:true,signal})
   signal.addEventListener('abort',stop,{once:true})
  }
  name.oninput=update
  open()
 }

 function remove(member){
  confirmAction('Fjern personlig adgang?',[projectLabel(),identity(member),
   h('p','','Personlig adgang til projektet, dets links og eventuelle databaser fjernes.'),
   member.databases.map(a=>grantLine(a.databaseId,a.accessLevel)),h('p','muted',retained)],
  {action:'remove',userId:member.id},'Fjern adgang','Personlig adgang er fjernet.')
 }

 function confirmAction(title,summary,data,label,message,back){
  const body=h('div','stack pp-dialog',summary)
  const {form}=dialog(title,body,async()=>{
   try{
    await api(url,{version:p.version,...data},signal)
   }catch(e){
    if(!live())return false
    if(e.status===409||e.status===404){
     form.onsubmit=event=>event.preventDefault()
     form.querySelector('footer').replaceChildren(button('Luk',null,()=>$('dialog').close()),refresh())
    }
    throw e
   }
   try{await refreshMe()}catch{message+=' Genindlæs siden for at opdatere din adgang.'}
   if(!live())return false
   toast(message)
   reload()
  },label,data.action==='remove')
  if(back)form.querySelector('footer').prepend(button('Tilbage','ArrowLeft',back,'quiet pp-back'))
  const heading=form.querySelector('h2')
  heading.tabIndex=-1
  heading.focus()
 }

 load()
 return panel
}
