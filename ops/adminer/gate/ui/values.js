import './values.css'
import {h,$,button,dialog,friendly,icon,input,num,select,toast} from './common.js'

export function cell(value,name,editable,open){
 const label=(editable?'Rediger ':'Vis ')+name
 return h('button',{type:'button',class:'cell'+(value==null?' null':'')+(editable?' editable':''),
  title:label,onclick:open},value==null?'NULL':value===''?'""':value.slice(0,350))
}

const shortcut=/Mac|iPhone|iPad/.test(navigator.platform)?'⌘':'Ctrl'
const preview=value=>value===null?'NULL':value===''?'Tom tekst':value.length>100?value.slice(0,100)+'…':value

function valueField(column,editable,notify){
 const {name,type,value:original,nullable,pk}=column
 const max=Number(/^(?:character varying|character|varchar|char)\((\d+)\)$/i.exec(type)?.[1])
 const bool=editable&&/^(boolean|bool)$/i.test(type)&&[null,'t','f','true','false'].includes(original)
 const longBool=original==='true'||original==='false'
 const yes=longBool?'true':'t',no=longBool?'false':'f'
 const control=bool?select([[yes,'true'],[no,'false']],original??yes,name):
  h('textarea',{rows:1,'aria-label':name,readOnly:!editable,value:original??'',spellcheck:'false',
   autocapitalize:'off',autocomplete:'off',placeholder:original===null?'NULL':'Tom tekst'})
 const initial=control.value
 const nil=editable&&nullable?input('','',{type:'checkbox',checked:original===null,'aria-label':'Sæt '+name+' til NULL'}):null
 const nullDisplay=h('div','value-null','NULL')
 const isNull=()=>nil?nil.checked:original===null
 function current(){
  if(isNull())return null
  const text=control.value
  // Textareas normalize line endings. A visit must not silently change a field.
  if(original!==null&&text===initial)return original
  return original?.includes('\r\n')&&!/(^|[^\r])\n/.test(original)?text.replaceAll('\n','\r\n'):text
 }
 const dirty=()=>current()!==original
 const stats=h('small','muted')
 const feedback=h('span',{class:'sr',role:'status'})
 const copy=button('Kopiér','Copy',async()=>{
  try{
   await navigator.clipboard.writeText(current()??'NULL')
   feedback.className='sr'
   feedback.textContent='Værdien er kopieret.'
   copy.replaceChildren(icon('Check',15),'Kopieret')
   setTimeout(()=>copy.replaceChildren(icon('Copy',15),'Kopiér'),1600)
  }catch{
   feedback.className='error'
   feedback.textContent='Kunne ikke kopiere. Markér teksten og kopiér manuelt.'
   control.focus();control.select?.()
  }
 },'quiet value-copy','Kopiér '+name)
 const reset=button('Nulstil','RotateCw',()=>{
  control.value=initial
  if(nil)nil.checked=original===null
  change()
  focus()
 },'quiet value-reset','Nulstil '+name)
 const before=h('div','value-before',h('span','muted','Før'),h('code','',preview(original)),reset)
 const field=h('div','value-field',
  h('div','value-label',h('div','value-name',h('strong','',pk&&icon('KeyRound',15),name),type&&h('code','',type)),copy),
  control,nil&&nullDisplay,feedback,
  h('div','value-details',nil&&h('label','check',nil,'Sæt til NULL'),stats),
  editable&&before)
 function resize(){
  if(bool||control.hidden||!control.isConnected)return
  control.style.height='auto'
  control.style.height=control.scrollHeight+2+'px'
 }
 function draw(){
  const empty=isNull()
  control.disabled=control.hidden=!!nil&&empty
  nullDisplay.hidden=!empty
  if(!bool)control.placeholder=empty?'NULL':'Tom tekst'
  const text=current()
  before.hidden=text===original
  // PostgreSQL counts Unicode characters, not UTF-16 code units.
  const length=text==null?0:text.length-(text.match(/[\uDC00-\uDFFF]/g)?.length??0)
  stats.className=length>max?'error':'muted'
  stats.textContent=empty||bool?'':text===''?'Tom tekst':
   num(length)+(max?' af '+num(max):'')+' tegn'
  resize()
 }
 function focus(){
  if(control.disabled){nil?.focus({preventScroll:true});return}
  control.focus({preventScroll:true})
  if(!bool&&control.scrollHeight>control.clientHeight){
   control.setSelectionRange(0,0)
   control.scrollTop=0
  }
 }
 function change(){draw();notify()}
 control.addEventListener(bool?'change':'input',change)
 if(nil)nil.onchange=()=>{change();if(!nil.checked)focus()}
 draw()
 return {field,current,dirty,focus,resize,name,pk}
}

export function openValues({db,source,row,fields,whole=false,reason,save,refresh}){
 const editable=!!save
 const title=editable?(whole?'Rediger række':'Rediger celle'):'Celleværdi'
 const context=h('div','value-context',icon('Database',15),h('strong','',friendly(db)),
  icon('ChevronRight',14),h('code','',source),h('span','value-row','Række '+num(row)))
 const parts=fields.map(c=>valueField(c,editable,update))
 const inputs=h('fieldset','value-fields',parts.map(p=>p.field))
 const primary=h('p','warning',icon('KeyRound',15),'Du ændrer rækkens primærnøgle.')
 const note=h('div',{class:'value-note',role:'status'})
 const conflict=h('div','value-conflict',h('span','','Kopiér dine ændringer, inden du henter den nyeste række.'),
  button('Hent seneste','RotateCw',()=>{
   if(canDismiss()){$('dialog').close();refresh()}
  }))
 conflict.hidden=true
 const body=h('div','values',context,inputs,editable&&primary,
  !editable&&h('div','value-reason',icon('LockKeyhole',15),h('span','',reason)))
 let saving=false,stale=false
 const changed=()=>parts.filter(p=>p.dirty())
 const canDismiss=()=>!saving&&(!changed().length||window.confirm('Vil du kassere dine ændringer?'))
 const {form,confirm,err}=dialog(title,body,editable?submit:null,'Gem ændringer',false,canDismiss)
 form.classList.add('values-form')
 if(whole)form.classList.add('values-row')
 form.querySelector('h2').prepend(icon(editable?'Pencil':'Eye',18))
 const footer=form.querySelector('footer')
 if(editable){
  footer.prepend(note)
  confirm.prepend(icon('Check',16))
  confirm.title='Gem ændringer ('+shortcut+'+Enter)'
  confirm.setAttribute('aria-keyshortcuts',shortcut==='⌘'?'Meta+Enter':'Control+Enter')
  err.after(conflict)
  form.onkeydown=e=>{
   if(e.key==='Enter'&&(e.ctrlKey||e.metaKey)&&!e.isComposing){
    e.preventDefault()
    if(!confirm.disabled&&!saving&&!stale)form.requestSubmit()
   }
  }
 }
 function update(){
  const changes=changed()
  confirm.disabled=!changes.length||saving||stale
  primary.hidden=!changes.some(p=>p.pk)
  note.textContent=whole?(changes.length===1?'1 felt ændret':num(changes.length)+' felter ændret'):shortcut+' + Enter'
  if(!stale)err.textContent=''
 }
 async function submit(){
  const changes=changed()
  if(!changes.length||saving||stale)return false
  saving=inputs.disabled=true
  confirm.lastChild.textContent='Gemmer…'
  try{
   await save(Object.fromEntries(changes.map(p=>[p.name,p.current()])))
  }catch(e){
   if(e.status===409){
    stale=true
    confirm.hidden=true
    note.hidden=true
    conflict.hidden=false
   }
   err.textContent=e.message
   ;(stale?conflict:err).scrollIntoView?.({block:'nearest'})
   return false
  }finally{
   saving=inputs.disabled=false
   confirm.lastChild.textContent='Gem ændringer'
  }
  toast(whole?'Rækken er gemt':fields[0].name+' er gemt')
  refresh()
 }
 const events=new AbortController()
 const resize=()=>parts.forEach(p=>p.resize())
 window.addEventListener('resize',resize,{signal:events.signal})
 if(editable)window.addEventListener('beforeunload',event=>{
  if(saving||changed().length){event.preventDefault();event.returnValue=true}
 },{signal:events.signal})
 const modal=$('dialog')
 modal.addEventListener('close',()=>{
  events.abort()
  if(!modal.open&&form.isConnected){modal.oncancel=null;form.remove()}
 },{once:true})
 update()
 resize()
 parts[0]?.focus()
}
