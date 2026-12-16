import {h,button,input,icon,grid,empty,request,toast,loading,failed,quote,relation,invoke,num,bytes,friendly,right,badge,inspect,confirmAction} from './common.js'
import {renderSql} from './sql.js'
import {showRows,structure,createObject} from './records.js'
import {exportData} from './transfer.js'
import {connectionButton} from './connection.js'
import {projectButton} from './links.js'

const kinds={table:['Table2','Tabel'],view:['Eye','Visning'],materialized:['Eye','Materialiseret visning'],sequence:['Hash','Sekvens'],function:['Braces','Funktion'],procedure:['Braces','Procedure']}
export function workspace(root,{me,db,params,route,filters,chooseDb}){
 const controller=new AbortController(),signal=controller.signal
 const names=input('Find objekt','',{type:'search'})
 const treeNode=h('div','tree'),left=h('aside','',button(friendly(db),'Database',()=>chooseDb(d=>route('/',{db:d.id})),'switcher','Skift database'),
  h('div','search',icon('Search'),names),treeNode)
 const head=h('div','workhead'),body=h('div','workbody'),main=h('section','desk',head,body)
 const side=button('','PanelLeft',()=>root.classList.toggle('toggled'),'quiet','Vis eller skjul objekter')
 const title=h('div','crumbs',side,button('Databaser',null,()=>route('/',{view:'databases'}),'quiet'),icon('ChevronRight',15),h('strong','',friendly(db)),right(db))
 root.append(left,main)
 const connection=h('div','actions',h('code','muted address',db.host+':'+db.port),projectButton(db,me,route),connectionButton(db))
 head.append(h('div','line',title,connection));body.append(loading())
 let tree,selected,schema,table,current,cleanup
 const view=params.get('view')||'overview'
 function navigate(view,table,s=schema,extra={}){
  route('/',{db:db.id,view,schema:s,table,...extra})
 }
 function sql(seed){
  if(view==='sql'&&!seed)return
  if(seed)sessionStorage.setItem('seed:'+me.sub+':'+db.id,seed)
  navigate('sql',table)
 }
 const showObject=(s,o)=>{
  if(o.kind==='function'||o.kind==='procedure')return sql('SELECT pg_get_functiondef('+("'"+(relation(s,o.name)+'('+(o.args||'')+')').replaceAll("'","''")+"'")+'::regprocedure);')
  navigate('data',o.name,s)
 }
 function renderTree(){
  if(!tree)return
  const q=names.value.toLocaleLowerCase('da')
  treeNode.replaceChildren(h('div','line',h('strong','', 'Objekter'),h('div','actions compact',button('','RotateCw',refresh,'quiet','Hent objekter igen'),
   tree.canDdl&&button('','Plus',()=>createObject({schema,ddl}),'quiet','Opret objekt'))))
  for(const s of tree.schemas){
   const objects=s.objects.filter(o=>o.name.toLocaleLowerCase('da').includes(q))
   if(q&&!objects.length)continue
   const section=h('details','',h('summary','',icon('ChevronRight',14),icon('Folder',15),s.name,h('small','muted',objects.length)))
   section.open=s.name===schema||!!q
   section.append(button('Oversigt','Layers3',()=>navigate('overview',null,s.name),'treeitem '+(s.name===schema&&view==='overview'?'active':'')))
   for(const o of objects)section.append(button(o.name,kinds[o.kind][0],()=>showObject(s.name,o),'treeitem '+(table===o.name&&schema===s.name?'active':''),o.name+' ('+kinds[o.kind][1]+')'))
   treeNode.append(section)
  }
  if(treeNode.children.length===1)treeNode.append(h('p','muted',q?'Ingen match':'Ingen tilgængelige skemaer.'))
 }
 names.oninput=renderTree
 async function refresh(){
  tree=await request(db,'tree',{},signal)
  // An administrator may have changed the invitation since /api/me was fetched.
  if(db.canEdit!==tree.canWrite||db.canDdl!==tree.canDdl){
   db.canEdit=tree.canWrite
   db.canDdl=tree.canDdl
   db.access=db.canDdl?'Fuld adgang':db.canEdit?'Redigering':'Kun læsning'
   title.lastElementChild.replaceWith(right(db))
  }
  selected=tree.schemas.find(s=>s.name===(params.get('schema')||'public'))||tree.schemas[0]
  schema=selected?.name||'public'
  table=params.get('table')||''
  current=selected?.objects.find(o=>o.name===table&&!['function','procedure'].includes(o.kind))
  renderTree()
 }
 async function ddl(statement,reset=false){
  await request(db,'sql',{sql:statement})
  toast('Ændringerne er gemt')
  navigate(reset?'overview':view,reset?null:table)
 }
 function overview(){
  const items=selected?.objects||[]
  const tools=h('div','line tools',h('div','',h('h1','',schema),h('p','muted','PostgreSQL '+tree.version.split(' ')[0]+'  /  '+db.database+'  /  '+bytes(tree.size))),
   h('div','actions',button('SQL-editor','SquareTerminal',()=>sql()),
    items.some(o=>o.kind==='table')&&button('Eksportér','Download',()=>exportData(db,schema,'')),
    tree.canDdl&&button('Opret objekt','Plus',()=>createObject({schema,ddl}),'primary')))
  body.append(tools)
  if(!items.length){
   body.append(empty('Ingen objekter i '+schema,tree.canDdl?'Opret en tabel, eller indlæs en SQL-fil i editoren.':'Dette skema er tomt.',
    tree.canDdl?button('Opret tabel','Plus',()=>createObject({schema,ddl}),'primary'):button('Åbn SQL-editor','SquareTerminal',()=>sql())))
   return
  }
  body.append(grid(['Objekt','Type','Anslåede rækker','Størrelse','Kommentar',''],items.map(o=>[
    button(o.name,kinds[o.kind][0],()=>showObject(schema,o),'textlink'),kinds[o.kind][1],num(o.rows),bytes(o.size),o.comment||o.args||'–',
    ['table','view','materialized','sequence'].includes(o.kind)&&button('Struktur','Columns3',()=>navigate('structure',o.name),'quiet') ])))
 }
 async function load(){
  body.replaceChildren(loading())
  try{
   await refresh()
   if(signal.aborted)return
   if(!current)table=''
   const tabs=h('div','tabs',button('Oversigt','Layers3',()=>navigate('overview'),view==='overview'?'active':''),
    table&&button('Data','Table2',()=>navigate('data',table),view==='data'?'active':''),
    table&&button('Struktur','Columns3',()=>navigate('structure',table),view==='structure'?'active':''),
    button('SQL-editor','SquareTerminal',()=>sql(),view==='sql'?'active':''))
   head.replaceChildren(h('div','line',title,connection),tabs)
   body.replaceChildren()
   const context={me,db,params,filters,tree,table,schema,sql,refresh,signal,ddl,kind:current?.kind}
   if(view==='sql'){
    const key='seed:'+me.sub+':'+db.id,seed=sessionStorage.getItem(key)
    sessionStorage.removeItem(key)
    cleanup=renderSql(body,{...context,seed})
   }else if(!table||view==='overview')overview()
   else{
    body.append(h('h1','object',h('span','muted',schema+'.'),table),loading())
    const meta=await request(db,'structure',{schema,table},signal)
    if(signal.aborted)return
    body.lastElementChild.remove()
    if(view==='structure')structure(body,{...context,meta})
    else showRows(body,{...context,meta})
   }
  }catch(e){if(!signal.aborted)body.replaceChildren(failed(e,load))}
 }
 load()
 return ()=>{controller.abort();cleanup?.()}
}
