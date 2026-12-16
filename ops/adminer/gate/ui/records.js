import {h,button,input,field,dialog,confirmAction,select,icon,grid,empty,request,cell,toast,loading,failed,quote,relation,invoke,num} from './common.js'
import {exportData,importData} from './transfer.js'

export function showRows(container,{db,schema,table,params,filters,meta,sql,signal,kind}){
 const options={limit:Math.min(500,Math.max(1,+params.get('limit')||50)),offset:Math.max(0,+params.get('offset')||0),
  sort:params.get('sort')||'',desc:params.get('dir')==='desc',column:params.get('col')||'',operator:params.get('op')||'contains'}
 const names=meta.columns.map(x=>x.name)
 const search=input('Søg i rækker',params.get('q')||'',{type:'search'})
 const column=select([['','Alle kolonner'],...names],options.column,'Kolonne',v=>{options.column=v;operator.value='contains';toggle()})
 const ops=[['contains','Indeholder'],['starts','Begynder med'],['eq','='],['ne','≠'],['gt','>'],['gte','≥'],['lt','<'],['lte','≤'],['null','Er NULL'],['notnull','Er ikke NULL']]
 const operator=select(ops,options.operator,'Betingelse',toggle)
 function toggle(){
  operator.disabled=!column.value
  search.disabled=['null','notnull'].includes(operator.value)
 }
 toggle()
 const results=h('div','tablebody'),footer=h('div','line pager')
 const filter=h('form','actions rowfilter',column,operator,search,h('button',{type:'submit'},icon('Search'),'Søg'))
 filter.onsubmit=e=>{e.preventDefault();reload(0)}
 const actions=h('div','actions',
  button('','RotateCw',()=>reload(),'quiet','Opdater rækker'),
  button('SQL','SquareTerminal',()=>sql('SELECT *\nFROM '+relation(schema,table)+'\nLIMIT 100;')),
  kind==='table'&&button('Eksportér','Download',()=>exportData(db,schema,table)),
  meta.canWrite&&button('Importér','Upload',()=>importData(db,schema,table,()=>reload(0))),
  meta.canWrite&&button('Ny række','Plus',()=>edit(), 'primary'))
 container.append(h('div','line tools',filter,actions),results,footer)
 let data,revision=0
 function reference(i){
  return {key:Object.fromEntries(data.primaryKey.map(k=>[k,data.rows[i][names.indexOf(k)]])),version:data.versions[i]}
 }
 function edit(i,clone=false){
  const updating=i!=null&&!clone
  const values=[]
  const fields=meta.columns.filter(c=>!c.generated&&!c.identity).map(c=>{
   const original=i==null||(clone&&c.pk)?undefined:data.rows[i][names.indexOf(c.name)]
   const modes=[['skip',updating?'Uændret':'Standard'],['value','Værdi']]
   if(c.nullable)modes.push(['null','NULL'])
   const val=h('textarea',{rows:1,placeholder:c.default||c.type,'aria-label':c.name,value:original??''})
   const mode=select(modes,clone&&original!==undefined?(original===null?'null':'value'):'skip','Værdi for '+c.name,
    m=>{val.disabled=m==='null';if(m==='skip')val.value=original??''})
   val.oninput=()=>{mode.value='value'}
   values.push({c,mode,val})
   return h('div','valuefield',h('label','',c.name,h('small','muted',c.type)),val,mode)
  })
  const ref=updating?reference(i):{}
  dialog((updating?'Rediger række i ':clone?'Kopiér række til ':'Ny række i ')+table,fields.length?fields:h('p','muted','Rækken oprettes med standardværdier.'),async()=>{
   const edits=Object.fromEntries(values.filter(x=>x.mode.value!=='skip').map(({c,mode,val})=>[c.name,mode.value==='null'?null:val.value]))
   if(updating&&!Object.keys(edits).length)throw Error('Ingen ændringer.')
   await request(db,updating?'update':'insert',{schema,table,values:edits,...ref})
   toast(updating?'Rækken er gemt':'Rækken er oprettet');reload()
  },updating?'Gem ændringer':'Opret række')
 }
 function remove(i){
  const ref=reference(i)
  confirmAction('Slet række i '+table+'?',Object.entries(ref.key).map(([k,v])=>k+' = '+v).join(', ')+'. Tilknyttede rækker kan også blive slettet.',async()=>{
   await request(db,'delete',{schema,table,...ref});toast('Rækken er slettet')
   reload(data.rows.length===1?Math.max(0,options.offset-options.limit):options.offset)
  })
 }
 async function reload(offset=options.offset){
  const stamp=++revision
  Object.assign(options,{offset,column:column.value,operator:operator.value,filter:search.disabled?'':search.value})
  filters({limit:options.limit,offset,sort:options.sort,dir:options.desc?'desc':'',col:options.column,op:options.operator,q:options.filter})
  results.replaceChildren(loading());footer.replaceChildren()
  try{
   const next=await request(db,'rows',{schema,table,...options},signal)
   if(stamp!==revision||signal.aborted)return
   data=next
   const editable=data.canWrite&&data.primaryKey.length>0
   const heads=data.columns.map((name,i)=>button(name,options.sort===name?(options.desc?'ArrowDown':'ArrowUp'):meta.columns[i]?.pk?'KeyRound':null,()=>{
    options.desc=options.sort===name&&!options.desc;options.sort=name;reload(0)
   },'quiet','Sortér efter '+name))
   const rows=data.rows.map((row,i)=>[...(data.canWrite?[h('div','actions compact',
    editable&&button('','Pencil',()=>edit(i),'quiet','Rediger række'),
    button('','Copy',()=>edit(i,true),'quiet','Kopiér række'),
    editable&&button('','Trash2',()=>remove(i),'quiet remove','Slet række'))]:[]),
    ...row.map((v,j)=>cell(v,data.columns[j]))])
   results.replaceChildren(grid([...(data.canWrite?['Handlinger']:[]),...heads],rows,'data'))
   if(!data.rows.length)results.append(empty('Ingen rækker',options.filter?'Prøv at ændre filteret.':'Der er ingen rækker at vise på denne side.'))
   const prev=button('','ChevronLeft',()=>reload(Math.max(0,offset-options.limit)),'','Forrige side')
   const nextPage=button('','ChevronRight',()=>reload(offset+options.limit),'','Næste side')
   prev.disabled=!offset;nextPage.disabled=!data.hasMore
   footer.replaceChildren(h('span','muted',data.rows.length?'Række '+num(offset+1)+'–'+num(offset+data.rows.length):'0 rækker',
    data.canWrite&&!editable?' • Redigering kræver en primærnøgle.':''),
    h('div','actions',select([25,50,100,250,500].map(n=>[n,n+' pr. side']),options.limit,'Rækker pr. side',n=>{options.limit=Number(n);reload(0)}),prev,nextPage))
  }catch(e){if(!signal.aborted&&stamp===revision)results.replaceChildren(failed(e,()=>reload()))}
 }
 reload()
}

const types=['text','integer','bigint','smallint','boolean','uuid','date','timestamp','timestamptz','time','numeric','real','double precision','json','jsonb','varchar(255)','bytea','text[]']
function identifier(name){
 const str=name.trim()
 if(!str||new TextEncoder().encode(str).length>63)throw Error('Vælg et navn på højst 63 byte.')
 return quote(str)
}
function columnForm({name='',type='text',pk=false,nullable=true}={},edit=false){
 const n=input('Kolonnenavn',name,{required:true}),t=select([...new Set([type,...types])],type,'Datatype')
 const primary=h('input',{type:'checkbox',checked:pk}),optional=h('input',{type:'checkbox',checked:nullable&&!pk})
 const identity=h('input',{type:'checkbox',checked:pk&&type==='bigint'})
 const node=h('div','colform',h('div','actions',n,t),h('div','actions',
  !edit&&h('label','check',primary,'Primærnøgle'),h('label','check',optional,'Tillad NULL'),!edit&&h('label','check',identity,'Autonummer')))
 function set(){if(primary.checked)optional.checked=false;optional.disabled=primary.checked}
 primary.onchange=set;set()
 const spec=()=>{
  if(identity.checked&&!['integer','smallint','bigint'].includes(t.value))throw Error('Autonummer kræver en heltalstype.')
  return identifier(n.value)+' '+t.value+(identity.checked?' GENERATED BY DEFAULT AS IDENTITY':'')+(primary.checked?' PRIMARY KEY':optional.checked?'':' NOT NULL')
 }
 return {node,n,t,primary,optional,spec}
}
export function createObject({schema,ddl}){
 const type=select([['table','Tabel'],['schema','Skema'],['view','Visning'],['sequence','Sekvens']],null,'Objekttype',update)
 const name=input('Navn','',{required:true})
 const columns=h('div','stack'),query=h('textarea',{rows:5,placeholder:'SELECT …','aria-label':'SQL til visning'})
 const all=[]
 function add(c){
  const item=columnForm(c)
  item.node.append(button('','X',()=>{item.node.remove();all.splice(all.indexOf(item),1)},'quiet','Fjern kolonne'))
  columns.append(item.node);all.push(item)
 }
 const more=button('Tilføj kolonne','Plus',()=>add())
 function update(){columns.hidden=more.hidden=type.value!=='table';query.hidden=type.value!=='view'}
 add({name:'id',type:'bigint',pk:true});update()
 dialog('Opret objekt',[h('div','actions',type,name),columns,more,query],async()=>{
  const id=identifier(name.value),target=quote(schema)+'.'+id
  if(type.value==='schema')return ddl('CREATE SCHEMA '+id)
  if(type.value==='sequence')return ddl('CREATE SEQUENCE '+target)
  if(type.value==='view'){
   if(!/^\s*(select|with)\b/i.test(query.value)||query.value.includes(';'))throw Error('Angiv én SELECT uden afsluttende semikolon.')
   return ddl('CREATE VIEW '+target+' AS '+query.value)
  }
  if(!all.length)throw Error('Tilføj mindst én kolonne.')
  return ddl('CREATE TABLE '+target+' ('+all.map(c=>c.spec()).join(', ')+')')
 },'Opret')
}
export function structure(container,{schema,table,meta,kind,ddl,sql,tree}){
 const alterTable=tree.canDdl&&meta.canWrite
 const qualified=relation(schema,table),alter='ALTER TABLE '+qualified+' '
 function editColumn(c){
  const item=columnForm(c,!!c)
  dialog(c?'Rediger '+c.name:'Ny kolonne',item.node,async()=>{
   if(!c)return ddl(alter+'ADD COLUMN '+item.spec())
   const changes=[],col=quote(c.name),n=identifier(item.n.value)
   if(item.t.value!==c.type)changes.push(alter+'ALTER COLUMN '+col+' TYPE '+item.t.value)
   if(item.optional.checked!==c.nullable)changes.push(alter+'ALTER COLUMN '+col+(c.nullable?' SET':' DROP')+' NOT NULL')
   if(col!==n)changes.push(alter+'RENAME COLUMN '+col+' TO '+n)
   if(!changes.length)throw Error('Ingen ændringer.')
   return ddl(changes.join(';\n'))
  })
 }
 function key(){
  const target=select(tree.schemas.flatMap(s=>s.objects.filter(o=>o.kind==='table').map(o=>relation(s.name,o.name))),null,'Referencetabel')
  const col=select(meta.columns.map(c=>c.name),null,'Denne kolonne')
  const ref=input('Refereret kolonne','id')
  const type=select([['index','Indeks'],['unique','Unikt indeks'],['foreign','Fremmednøgle'],['pk','Primærnøgle']],null,'Type',()=>{refs.hidden=type.value!=='foreign'})
  const refs=h('div',{class:'stack',hidden:true},field('Referencetabel',target),field('Kolonne',ref))
  dialog('Tilføj indeks eller nøgle',[type,col,refs],async()=>{
   const cols=' ('+quote(col.value)+')'
   if(type.value==='pk')return ddl(alter+'ADD PRIMARY KEY'+cols)
   if(type.value==='foreign')return ddl(alter+'ADD FOREIGN KEY'+cols+' REFERENCES '+target.value+' ('+identifier(ref.value)+')')
   return ddl('CREATE '+(type.value==='unique'?'UNIQUE ':'')+'INDEX ON '+qualified+cols)
  },'Opret')
 }
 const actions=alterTable?h('div','actions',button('Indeks eller nøgle','KeyRound',key),button('Kolonne','Plus',()=>editColumn(),'primary')):null
 container.append(h('div','line tools',h('h2','', 'Kolonner'),actions),grid(['Navn','Datatype','NULL','Standard','Kommentar',''],meta.columns.map(c=>[
 h('div','actions',c.pk&&icon('KeyRound',15),c.name),h('code','',c.type),c.nullable?'Ja':'Nej',c.identity?'Identitet':c.default||'–',c.comment||'–',
 alterTable&&h('div','actions',button('','Pencil',()=>editColumn(c),'quiet','Rediger '+c.name),
 button('','Trash2',()=>confirmAction('Slet kolonnen '+c.name+'?','Alle værdier i kolonnen slettes fra '+table+'.',()=>ddl(alter+'DROP COLUMN '+quote(c.name))),'quiet remove','Slet '+c.name))])))
 if(meta.definition)container.append(h('pre','',meta.definition))
 for(const [name,items] of [['Indekser',meta.indexes],['Begrænsninger',meta.constraints],['Triggere',meta.triggers]]){
  if(!items.length)continue
  container.append(h('h2','sectionTitle',name),grid(['Navn','Definition',''],items.map(x=>[x.name,h('code','definition',x.definition),
    alterTable&&button('','Trash2',()=>confirmAction('Fjern '+x.name+'?',x.definition,()=>ddl(x.kind==='index'?'DROP INDEX '+quote(schema)+'.'+quote(x.name):x.kind==='trigger'?'DROP TRIGGER '+quote(x.name)+' ON '+qualified:alter+'DROP CONSTRAINT '+quote(x.name))),'quiet remove','Fjern '+x.name)])))
 }
 if(tree.canDdl&&['view','materialized','sequence','table'].includes(kind)){
  const obj=({view:'VIEW',materialized:'MATERIALIZED VIEW',sequence:'SEQUENCE',table:'TABLE'})[kind]+' '+qualified
  container.append(h('div','actions sectionTitle',
   button('Omdøb','Pencil',()=>{const name=input('Nyt navn',table);dialog('Omdøb '+table,name,()=>ddl('ALTER '+obj+' RENAME TO '+identifier(name.value),true))}),
   kind==='table'&&button('Tøm tabel','Trash2',()=>confirmAction('Tøm '+table+'?','Alle rækker slettes. Kolonnerne bevares.',()=>ddl('TRUNCATE TABLE '+qualified),'Tøm tabel')),
   button('Slet objekt','Trash2',()=>confirmAction('Slet '+table+'?','Hele objektet og dets data slettes fra '+schema+'.',()=>ddl('DROP '+obj,true)),'danger')))
 }
}
