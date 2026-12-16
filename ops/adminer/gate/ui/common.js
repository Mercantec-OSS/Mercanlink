import {createElement, Sun, Moon, Globe, Server, Database, DatabaseZap, Search, Star, PanelLeft, CodeXml, Plus, Play, X, Table2, FileText, Columns3,
 ChevronDown, ChevronRight, ChevronLeft, ArrowUpRight, ArrowUp, ArrowDown, ArrowLeft, ArrowRight, KeyRound, MoreHorizontal,
 ListFilter, RotateCw, SquareTerminal, Settings2, LogOut, Users, UserPlus, Copy, Pencil, Trash2, Download, Upload,
 Layers3, Eye, LockKeyhole, Braces, Clock3, Hash, Check, ShieldCheck, Menu, CircleAlert, Square, Network, Link2, Box, BookOpen, Rows3, Folder, ClipboardList, Ellipsis, FileCode2, PanelTop, CircleHelp} from 'lucide'

const icons = {Sun,Moon,Globe,Server,Database,DatabaseZap,Search,Star,PanelLeft,CodeXml,Plus,Play,X,Table2,FileText,Columns3,
 ChevronDown,ChevronRight,ChevronLeft,ArrowUpRight,ArrowUp,ArrowDown,ArrowLeft,ArrowRight,KeyRound,MoreHorizontal,
 ListFilter,RotateCw,SquareTerminal,Settings2,LogOut,Users,UserPlus,Copy,Pencil,Trash2,Download,Upload,
 Layers3,Eye,LockKeyhole,Braces,Clock3,Hash,Check,ShieldCheck,Menu,CircleAlert,Square,Network,Link2,Box,BookOpen,Rows3,Folder,ClipboardList,Ellipsis,FileCode2,PanelTop,CircleHelp}
export const $=id=>document.getElementById(id)
export function icon(name,size=17){
 const svg=createElement(icons[name],{width:size,height:size,'aria-hidden':'true','stroke-width':1.7})
 return svg
}
export function h(tag,attrs,...children){
 const elem=document.createElement(tag)
 if(typeof attrs==='string')elem.className=attrs
 else for(const [k,v] of Object.entries(attrs||{})){
  if(k.startsWith('on'))elem.addEventListener(k.slice(2),v)
  else if(['disabled','checked','selected','value','hidden','readOnly','required','multiple'].includes(k))elem[k]=v
  else if(v!=null)elem.setAttribute(k,v)
 }
 elem.append(...children.flat(Infinity).filter(x=>x!=null&&x!==false))
 return elem
}
export function button(text,symbol,action,style='',hint=text){
 return h('button',{type:'button',class:style,title:hint,'aria-label':hint,onclick:e=>invoke(()=>action(e))},symbol&&icon(symbol),text||null)
}
export function input(placeholder,value='',attrs={}){
 return h('input',{placeholder,value,'aria-label':placeholder,autocomplete:'off',...attrs})
}
export function select(items,value,label,onchange){
 const s=h('select',{'aria-label':label},items.map(x=>h('option',{value:Array.isArray(x)?x[0]:x},Array.isArray(x)?x[1]:x)))
 if(value!=null)s.value=value
 if(onchange)s.addEventListener('change',()=>onchange(s.value))
 return s
}
export const field=(title,...nodes)=>h('label','field',h('span','',title),...nodes)
export const quote=str=>'"'+str.replaceAll('"','""')+'"'
export const relation=(schema,table)=>quote(schema)+'.'+quote(table)
export const num=n=>n==null?'–':Number(n).toLocaleString('da-DK')
export const bytes=n=>n==null?'–':n>1048576?(n/1048576).toLocaleString('da-DK',{maximumFractionDigits:1})+' MB':n>1024?Math.round(n/1024)+' kB':n+' B'
export const friendly=db=>db.name.replace(/^Postgres Lab · /,'')
export const right=({canEdit,access})=>h('span','badge '+(canEdit?'write':''),icon(canEdit?'Pencil':'LockKeyhole',13),access)
export const badge=db=>h('span','dbicon '+(db.id.startsWith('lab-')?'lab':db.id),icon('Database',20))
export const loading=()=>h('div',{class:'skeleton',role:'status','aria-label':'Henter data'},[1,2,3,4].map(()=>h('div')))
export const empty=(title,body,...actions)=>h('section','empty',icon('Layers3',28),h('h3','',title),h('p','muted',body),...actions)
export const failed=(e,retry)=>h('section','empty',icon('CircleAlert',28),h('h3','',e.message),retry&&button('Prøv igen','RotateCw',retry))
export function grid(headers,rows,cls=''){
 return h('div','scroll',h('table',cls,h('thead','',h('tr','',headers.map(x=>h('th',{scope:'col'},x)))),h('tbody','',rows.map(r=>r instanceof Node?r:h('tr','',r.map(c=>h('td','',c)))))))
}
let timer
export function toast(text,error=false){
 const t=$('toast');clearTimeout(timer);t.hidden=false;t.className=error?'error':''
 t.replaceChildren(icon(error?'CircleAlert':'Check'),text)
 timer=setTimeout(()=>{t.hidden=true},error?6000:3000)
}
export async function invoke(fn){
 try{return await fn()}catch(e){if(e.name!=='AbortError')toast(e.message,true)}
}
export async function api(url,data,signal){
 const opts={cache:'no-store',signal,headers:{'X-Portal':'1'}}
 if(data!==undefined){
  opts.method='POST'
  if(data instanceof FormData)opts.body=data
  else {opts.headers['Content-Type']='application/json';opts.body=JSON.stringify(data)}
 }
 const res=await fetch(url,opts)
 if(res.status===401||res.redirected){location.reload();throw Error('Din session er udløbet.')}
 if(!res.ok){
  const problem=await res.json().catch(()=>({}))
  throw Object.assign(Error(problem.error||'Kunne ikke fuldføre handlingen ('+res.status+').'),{status:res.status,position:problem.position,code:problem.code})
 }
 if(res.status===204)return
 if(res.headers.has('content-disposition'))return res
 return res.json()
}
export const request=(db,action,data={},signal)=>api('/api/db/'+encodeURIComponent(db.id)+'/'+action,data,signal)
export function download(blob,name){
 const link=h('a',{href:URL.createObjectURL(blob),download:name});link.click()
 setTimeout(()=>URL.revokeObjectURL(link.href),30000)
}
export function dialog(title,content,submit,save='Gem',danger=false){
 const d=$('dialog'),err=h('div',{role:'alert',class:'formerror'})
 const confirm=h('button',{type:'submit',class:danger?'danger':'primary'},save)
 const cancel=button(submit?'Annuller':'Luk','',()=>d.close())
 const form=h('form','',h('div','line',h('h2',{id:'dialogTitle'},title),button('','X',()=>d.close(),'quiet','Luk')),
 h('div','dialogbody',content,err),h('footer','actions',cancel,submit&&confirm))
 let busy=false
 d.oncancel=e=>{if(busy)e.preventDefault()}
 form.onsubmit=async e=>{
  e.preventDefault()
  if(!submit||busy)return
  busy=true;err.textContent=''
  const controls=[...form.querySelectorAll('button:not(:disabled)')]
  controls.forEach(c=>c.disabled=true)
  try{const result=await submit(form);if(result!==false&&form.isConnected)d.close()}
  catch(e){err.textContent=e.message}
  finally{busy=false;controls.forEach(c=>c.disabled=false)}
 }
 d.replaceChildren(form)
 if(!d.open)d.showModal()
 form.querySelector('input:not([type=checkbox]),textarea,select')?.focus()
 return {form,confirm}
}
export const confirmAction=(title,text,fn,save='Slet')=>dialog(title,h('p','',text),fn,save,true)
export function inspect(value,title){
 const txt=h('textarea',{readOnly:true,rows:10,'aria-label':title,value:value??'NULL'})
 dialog(title,[txt,button('Kopiér','Copy',async()=>{await navigator.clipboard.writeText(txt.value);$('dialog').close();toast('Kopieret')})])
}
export const cell=(value,name)=>value==null?h('span','null','NULL'):h('button',{class:'cell',type:'button',onclick:()=>inspect(value,name),title:'Vis hele værdien i '+name},value===''?'""':value.slice(0,350))
