import './style.css'
import {h,$,api,icon,input,select,button,toast,grid,empty,loading,right,badge,friendly,dialog,confirmAction,failed,invoke} from './common.js'
import {workspace} from './workspace.js'
import {connectionButton} from './connection.js'

let me, cleanup, directoryRequest, catTimer
const root=$('root')
const query=()=>new URLSearchParams(location.search)
const route=(path,params={})=>{
 const url=new URL(path,location.origin)
 for(const [k,v] of Object.entries(params))if(v!=null&&v!=='')url.searchParams.set(k,v)
 history.pushState({},'',url)
 render()
}
function filters(changes){
 const u=new URL(location.href)
 for(const [key,val] of Object.entries(changes))if(val)u.searchParams.set(key,val);else u.searchParams.delete(key)
 history.replaceState({},'',u)
}
const initial=name=>name?.trim().split(/\s+/).slice(0,2).map(s=>s[0]).join('').toUpperCase()||'–'
function chooseDb(next){
 const term=input('Søg i databaser')
 const result=h('div','stack')
 function update(){
  const list=me.databases.filter(d=>[d.name,d.database,d.port].join(' ').toLowerCase().includes(term.value.toLowerCase()))
  result.replaceChildren(...list.map(d=>button(friendly(d),'Database',()=>{$('dialog').close();next(d)},'pick')))
  if(!list.length)result.append('Ingen databaser fundet.')
 }
 term.oninput=update;update()
 dialog('Vælg database',[term,result])
}
async function logout(){
 await api('/auth/logout',{})
 sessionStorage.clear()
 location.replace('/signed-out')
}
function render(){
 if($('dialog').open)$('dialog').close()
 cleanup?.();cleanup=null;directoryRequest?.abort();clearTimeout(catTimer)
 const p=query(), admin=location.pathname==='/admin'&&me.admin
 const db=me.databases.find(x=>x.id===p.get('db'))
 const sql=!admin&&p.get('view')==='sql'
 const home=()=>route('/')
 const openSql=d=>route('/',{db:d.id,view:'sql'})
 $('top').replaceChildren(h('div','topinner',
  h('a',{href:'/',class:'brand','aria-label':'Mercantec Data Studio'},icon('Database',23),h('span','', 'Data Studio'),h('small','', 'Mercantec')),
  h('nav',{'aria-label':'Hovedmenu'},
   button('Databaser','Layers3',home,!admin&&!sql?'active':''),
   me.databases.length>0&&button('SQL-editor','SquareTerminal',()=>db?openSql(db):chooseDb(openSql),sql?'active':''),
   me.admin&&button('Adgang','Users',()=>route('/admin',{db:db?.id}),admin?'active':'')),
  h('div','account',h('span','avatar',initial(me.name)),h('div','who',me.name,me.admin&&h('small','muted','Administrator')),
   button('','LogOut',logout,'quiet','Log ud'))))
 root.className=(db&&!admin)?'work':'page'
 root.replaceChildren()
 if(admin)access(db||me.databases[0])
 else if(db)cleanup=workspace(root,{me,db,params:p,route,filters,chooseDb})
 else homePage()
}
function homePage(){
 const p=query(),term=input('Søg i databaser',p.get('q')||'',{type:'search'})
 const store='studio-stars:'+me.sub
 const stars=new Set(JSON.parse(sessionStorage.getItem(store)||'[]'))
 let sort=p.get('sort')||'default',group=p.get('group')||'all'
 const groups=h('div','tabs'),list=h('div','panel catalog')
 const change=(x)=>{group=x;filters({group:x==='all'?'':x});update()}
 const count=h('span','count',me.databases.length)
 function update(){
  groups.replaceChildren(...[['all','Alle'],['stars','Favoritter'],['projects','Projekter'],['lab','Lab']].map(([key,title])=>
   button(title,key==='stars'?'Star':null,()=>change(key),group===key?'active':'')))
  const dbs=me.databases.filter(d=>[d.name,d.host,d.port,d.database].join(' ').toLowerCase().includes(term.value.toLowerCase().trim())&&
   (group==='all'||(group==='stars'?stars.has(d.id):group==='lab'?d.id.startsWith('lab-'):!d.id.startsWith('lab-'))))
  if(sort==='name')dbs.sort((a,b)=>friendly(a).localeCompare(friendly(b),'da'))
  if(sort==='port')dbs.sort((a,b)=>a.port-b.port)
  if(sort==='default')dbs.sort((a,b)=>Number(stars.has(b.id))-Number(stars.has(a.id)))
  count.textContent=dbs.length
  if(!dbs.length){list.replaceChildren(empty(me.databases.length?'Ingen match':'Ingen tildelte databaser',
   me.databases.length?'Skift filter, eller prøv en anden søgning.':'Bed en administrator om at tildele dig adgang.',
   me.databases.length>0&&button('Nulstil filtre','RotateCw',()=>{term.value='';filters({q:''});change('all')})));return}
  list.replaceChildren(grid(['Database','PostgreSQL-vært','Port','Adgang',h('span','sr','Handlinger')],dbs.map(d=>{
   const open=()=>route('/',{db:d.id})
   const name=friendly(d)
   const star=button('','Star',()=>{if(stars.has(d.id))stars.delete(d.id);else stars.add(d.id)
    sessionStorage.setItem(store,JSON.stringify([...stars])); update()},'quiet fav '+(stars.has(d.id)?'on':''),(stars.has(d.id)?'Fjern fra favoritter, ':'Føj til favoritter, ')+name)
   star.setAttribute('aria-pressed',String(stars.has(d.id)))
   return h('tr',{onclick:e=>{if(!e.target.closest('button'))open()}},
    h('td','',h('div','identity',star,badge(d),h('div','name',button(name,null,open,'textlink'),h('small','muted',name===d.database?'Postgres Lab':d.database)))),
    h('td','host',d.host),h('td','',h('code','port',d.port)),h('td','',right(d)),
    h('td','',h('div','actions end',connectionButton(d,true),me.admin&&button('','Users',()=>route('/admin',{db:d.id}),'quiet','Administrer adgang til '+name),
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
function access(db){
 if(!db){root.append(empty('Ingen databaser','Kataloget er tomt. Prøv at hente databaserne igen.',button('Opdater','RotateCw',start)));return}
 const chooser=select(me.databases.map(d=>[d.id,friendly(d)+' ('+d.port+')']),db.id,'Database',id=>route('/admin',{db:id}))
 const people=h('div','stack',loading()),results=h('div','stack')
 const search=input('Søg efter navn eller e-mail','',{type:'search'})
 const notice=h('p','muted','Skriv mindst to tegn for at søge i Mercantec Auth.')
 let grants=[],matches=[],busy=false,ready=false
 root.append(h('div','headline',h('div','',h('h1','', 'Adgang'),h('p','muted','Administratorer i Mercantec Auth har adgang til alle databaser.'))),
 h('div','line panel context',h('div','actions',badge(db),chooser,right(db)),button('Åbn database','ArrowUpRight',()=>route('/',{db:db.id}))),
 h('div','split',h('section','panel pad',h('h2','', 'Giv adgang'),h('div','search',icon('Search'),search),notice,results),
 h('section','panel pad',h('h2','', 'Tildelte adgange'),people)))
 function row(user,grant){
  const id=user.id||user.userId,name=user.displayName||user.email||id
  const granted=grants.some(g=>g.userId===id)
  const act=async()=>{
   if(busy||!ready)return
   busy=true;draw()
   try{
    await api('/api/grants',{databaseId:db.id,userId:id,grant})
    if(grant)grants.push({...user,userId:id})
    else grants=grants.filter(g=>g.userId!==id)
    toast(grant?'Adgang tilføjet':'Adgang fjernet')
   } finally {busy=false;draw()}
  }
  const b=button(grant?'Giv adgang':'Fjern',grant?'UserPlus':'X',()=>confirmAction(
   grant?'Giv adgang?':'Fjern adgang?',name+' får '+(grant?db.access.toLowerCase()+' til ':'ikke længere særskilt adgang til ')+friendly(db)+'.',act,grant?'Giv adgang':'Fjern'),grant?'':'quiet')
  b.disabled=busy||!ready
  return h('div','person',h('span','avatar',initial(name)),h('div','name',name,h('small','muted',user.email)),grant&&granted?h('span','muted','Har adgang'):b)
 }
 function draw(){
  people.replaceChildren(...(grants.length?grants.map(u=>row(u,false)):[empty('Ingen tildelinger','Søg efter en bruger for at dele denne database.')]))
  results.replaceChildren(...matches.map(u=>row(u,true)))
 }
 async function load(){
  try{grants=(await api('/api/grants')).filter(g=>g.databaseId===db.id);ready=true;draw()}
  catch(e){people.replaceChildren(failed(e,load))}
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
 load()
}
async function start(){
 try{me=await api('/api/me');render()}
 catch(e){root.replaceChildren(failed(e,start))}
}
addEventListener('popstate',render)
addEventListener('pageshow',e=>{if(e.persisted)location.reload()})
start()
