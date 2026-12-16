import {createEditor} from './editor.js'
import {button, dialog, download, grid, h, icon, invoke, num, relation, request, toast} from './common.js'
import {cell, openValues} from './values.js'
import './sql.css'

// Keep drafts and history in this tab only. Never persist query results.
const workspaces = new Map()
const changes = /\b(?:insert|update|delete|merge|truncate|create|drop|alter|into|call|do|copy|nextval|setval|grant|revoke|comment|refresh|vacuum|reindex|cluster|security\s+label)\b/i
const ddl = /\b(?:create|drop|alter)\b/i
const shortcut = /Mac|iPhone|iPad/.test(navigator.platform) ? '⌘' : 'Ctrl'

function workspace(key) {
  if (!workspaces.has(key)) {
    let saved
    try { saved = JSON.parse(sessionStorage.getItem(key)) } catch {}
    if (!Array.isArray(saved?.tabs) || !Array.isArray(saved.history) || !saved.tabs[saved.index]) {
      saved = {tabs: [], index: 0, count: 0, history: []}
    }
    workspaces.set(key, saved)
  }
  return workspaces.get(key)
}

function spreadsheet(result, delimiter) {
  function field(value) {
    if (value == null) return ''
    let text = String(value)
    // Keep formulas from running when an exported text cell opens in a spreadsheet.
    if (/^\s*[=+@-]/.test(text) && !/^[+-]?\d+(?:\.\d+)?$/.test(text)) text = "'" + text
    if (delimiter === '\t' && !/["\r\n\t]/.test(text)) return text
    return '"' + text.replaceAll('"', '""') + '"'
  }
  return [result.columns, ...result.rows].map(row => row.map(field).join(delimiter)).join('\r\n')
}

export function renderSql(container, {db, schema, table, tree, me, refresh, seed}) {
  const key = 'sql.v1:' + me.sub + ':' + db.id
  const desk = workspace(key)
  const editors = new Map()
  const metadata = Object.create(null)
  for (const group of tree?.schemas ?? []) {
    const tables = metadata[group.name] = Object.create(null)
    for (const obj of group.objects ?? []) tables[obj.name] = (obj.columns || []).map(col => col.name ?? col)
  }
  let disposed = false, inFlight, saveTimer, pendingConfirmation = false
  const current = () => desk.tabs[desk.index]
  const editor = () => editors.get(current()).editor
  const tabs = h('div', {class:'sql-docs', role:'group', 'aria-label':'Åbne SQL-filer'})
  const panes = h('div','sql-editors')
  const output = h('section',{class:'sql-output','aria-label':'Resultater'})
  const info = h('span',{class:'muted',role:'status'})
  const run = button('Kør','Play',()=>execute('auto'),'primary','Kør markering eller hele filen ('+shortcut+'+Enter)')
  const all = button('Kør alt','FileText',()=>execute('all'),'quiet','Kør hele filen, også når tekst er markeret')
  const explain = button('Plan','Network',()=>execute('plan'),'quiet','Vis forespørgselsplan med EXPLAIN')
  const cancel = button('Afbryd','Square',()=>inFlight?.abort(),'danger')
  const file = h('input',{type:'file',accept:'.sql,text/plain',hidden:true,'aria-label':'Indlæs SQL-fil'})
  file.addEventListener('change',()=>invoke(async()=>{
    const chosen = file.files[0]
    file.value = ''
    if (!chosen) return
    if (chosen.size > 2 * 1024 * 1024) throw Error('SQL-filen må højst fylde 2 MB.')
    const text = await chosen.text()
    if (!disposed) openTab(text,chosen.name)
  }))
  const toolbar = h('div','sql-toolbar line',
    h('div','actions',run,all,explain,cancel),
    h('div','actions',
      button('Historik','Clock3',showHistory,'quiet'),
      button('','Upload',()=>file.click(),'quiet','Indlæs en SQL-fil i en ny fane'),
      button('','Download',saveFile,'quiet','Gem SQL-fil'),
      button('','CircleHelp',shortcuts,'quiet','Tastaturgenveje'),file))
  const add = button('','Plus',()=>openTab(''),'quiet','Ny SQL-fane')
  const root = h('section',{class:'sql-studio','aria-label':'SQL-editor'},
    h('div','sql-docbar',tabs,add),
    toolbar,panes,
    h('div','line sql-status',info,h('span','muted',shortcut+'+Enter kører markeringen eller hele filen')),
    output)
  container.replaceChildren(root)
  cancel.hidden = true

  function persist() {
    clearTimeout(saveTimer)
    try { sessionStorage.setItem(key,JSON.stringify(desk)) }
    catch {
      try { sessionStorage.removeItem(key) } catch {}
      info.textContent = 'Kladderne gemmes kun, mens siden er åben.'
    }
  }

  function saveFile() {
    const doc = current()
    download(new Blob([doc.text],{type:'text/plain;charset=utf-8'}),doc.name.replace(/\.sql$/i,'')+'.sql')
  }

  function openTab(text,name) {
    desk.count++
    desk.tabs.push({name:name || 'Forespørgsel '+desk.count,text})
    activate(desk.tabs.length-1)
  }

  function closeTab(index) {
    const doc = desk.tabs[index]
    if (inFlight) return
    if (doc.text.trim() && !confirm('Luk '+doc.name+' og kassér kladden?')) return
    const slot = editors.get(doc)
    slot?.editor.destroy()
    slot?.pane.remove()
    editors.delete(doc)
    if (index === desk.index) output.replaceChildren()
    desk.tabs.splice(index,1)
    if (!desk.tabs.length) return openTab('')
    activate(Math.min(desk.index - (index < desk.index ? 1 : 0),desk.tabs.length-1))
  }

  function drawTabs() {
    tabs.replaceChildren(...desk.tabs.map((doc,i)=>{
      const choose = button(doc.name,'FileCode2',()=>activate(i),'quiet')
      choose.setAttribute('aria-pressed',String(i===desk.index))
      const close = button('','X',()=>closeTab(i),'quiet','Luk '+doc.name)
      choose.disabled = close.disabled = !!inFlight
      return h('div',i===desk.index?'active':'',choose,close)
    }))
    tabs.querySelector('.active')?.scrollIntoView({block:'nearest',inline:'nearest'})
  }

  function activate(index,focus=true) {
    if (inFlight && desk.index!==index) {
      // One request at a time, including when a file picker finishes asynchronously.
      if (desk.tabs.length > tabs.children.length) { drawTabs(); persist() }
      toast('Vent på resultatet, eller afbryd kørslen.')
      return
    }
    const previous = current()
    desk.index = index
    const doc = current()
    for (const [tab,entry] of editors) entry.pane.hidden = tab!==doc
    if (!editors.has(doc)) {
      const pane = h('div','sql-pane')
      panes.append(pane)
      const cm = createEditor(pane,{
        value:doc.text, schema:metadata,
        onRun:()=>invoke(()=>execute('auto')),
        onChange:text=>{
          doc.text = text
          clearTimeout(saveTimer)
          saveTimer = setTimeout(persist,250)
        }
      })
      editors.set(doc,{pane,editor:cm})
    }
    drawTabs()
    if (previous !== doc || !output.childNodes.length) {
      info.textContent = ''
      output.replaceChildren(h('div','sql-initial',icon('Table2',20),db.canEdit?'Kør en forespørgsel for at se resultatet.':'Du har kun læseadgang. Kør en SELECT-forespørgsel for at se data.'))
    }
    if (focus) editor().focus()
    persist()
  }

  function shortcuts() {
    dialog('Tastaturgenveje',grid(['Genvej','Handling'],[
      [shortcut+'+Enter','Kør markeret SQL eller hele fanen'],
      ['Ctrl+Mellemrum','Vis forslag til SQL og tabeller'],
      ['Tab / Shift+Tab','Indryk markeringen eller fjern indrykningen'],
      [shortcut+'+Alt+L','Tilpas indrykning'],
      [shortcut+'+F','Find i SQL'],
      ['Esc, derefter Tab','Flyt fokus ud af editoren']
    ]))
  }

  function showHistory() {
    if (!desk.history.length) return dialog('Historik',h('p','muted','Her vises de sidste 20 kørsler i denne database.'))
    dialog('Historik',h('div','sql-history',desk.history.map(record=>{
      const load = button('Åbn','FileCode2',event=>{
        event.currentTarget.closest('dialog').close()
        openTab(record.text)
      },'quiet','Åbn i en ny fane')
      return h('div','line',h('div','',h('small','muted',record.time+'  '+record.status),h('pre','',record.text)),load)
    })))
  }

  function remember(text,status) {
    desk.history.unshift({text,status,time:new Date().toLocaleString('da-DK',{dateStyle:'short',timeStyle:'short'})})
    desk.history.length = Math.min(desk.history.length,20)
    persist()
  }

  function showResult(results,index=0) {
    const result = results[index]
    if (!result) {
      output.replaceChildren(h('p','sql-message','Udført.'))
      return
    }
    const choices = results.map((item,i)=>{
      const b = button('Resultat '+(i+1),'',()=>showResult(results,i),i===index?'active':'')
      b.setAttribute('aria-pressed',String(i===index))
      return b
    })
    const tools = h('div','actions')
    const bar = h('div','line sql-resultbar',h('div','tabs',choices),tools)
    output.replaceChildren(bar)
    if (!result.columns.length) {
      output.append(h('p','sql-message','Udført. '+num(result.affected)+' berørte rækker.'))
      return
    }
    tools.append(h('span','muted',num(result.rows.length)+(result.rows.length===1?' række':' rækker')),
      button('Kopiér','Copy',async()=>{
        await navigator.clipboard.writeText(spreadsheet(result,'\t'))
        toast('Resultatet er kopieret med kolonnenavne.')
      },'quiet','Kopiér viste rækker'),
      button('CSV','Download',()=>download(new Blob(['\ufeff',spreadsheet(result,';')],{type:'text/csv;charset=utf-8'}),
        'resultat-'+(index+1)+'.csv'),'quiet','Hent viste rækker som CSV'))
    if (result.truncated) output.append(h('p','sql-warning','Kun en del af resultatet vises. CSV og kopiering omfatter de viste rækker.'))
    if (result.columns[0] === 'QUERY PLAN' && result.columns.length === 1) {
      output.append(h('pre','sql-plan',result.rows.map(row=>row[0]).join('\n')))
      return
    }
    const heads = result.columns.map((name,i)=>h('span','sql-heading',name,h('small','muted',result.types[i])))
    output.append(grid(heads,result.rows.map((row,r)=>row.map((value,i)=>cell(value,result.columns[i],false,()=>
      openValues({db,source:'SQL-resultat',row:r+1,fields:[{name:result.columns[i],type:result.types[i],value}],
        reason:'SQL-resultater kan kun læses. Åbn tabellen for at redigere.'})))),'sql-result'))
    if (!result.rows.length) output.append(h('p','sql-message','Ingen rækker matchede forespørgslen.'))
  }

  function execute(mode) {
    if (inFlight || pendingConfirmation || disposed) return
    const selected = mode==='all' ? '' : editor().selection()
    const original = editor().get()
    const text = selected.trim() ? selected : original
    if (!text.trim()) { editor().focus(); return toast('Skriv SQL før du kører forespørgslen.') }
    let sql = text
    if (mode==='plan') {
      const single = text.trim().replace(/;$/,'')
      if (single.includes(';')) return toast('Markér én forespørgsel for at se planen.',true)
      sql = 'EXPLAIN (ANALYZE FALSE) ' + single
    }
    // A conservative confirmation, never a substitute for server-side permissions.
    if (mode!=='plan' && changes.test(sql)) {
      pendingConfirmation = true
      const {form} = dialog('Kør SQL i '+db.name+'?',[
        h('p','',!db.canEdit?'Du har kun læseadgang. Databasen afviser ændringer.':
          db.canDdl?'Forespørgslen kan ændre data eller databasestruktur. Kontrollér den før kørsel.':
          'Forespørgslen kan ændre data. Kontrollér den før kørsel. Databasens struktur er låst.'),
        h('pre','sql-preview',sql)
      ],()=>{
        form.closest('dialog').close()
        void invoke(()=>send())
      },'Kør SQL',true)
      form.closest('dialog').addEventListener('close',()=>pendingConfirmation=false,{once:true})
      return
    }
    return send()

    async function send() {
      if (disposed || inFlight) return
      const controller = inFlight = new AbortController()
      editor().highlightError(null)
      add.disabled = run.disabled = all.disabled = explain.disabled = true
      cancel.hidden = false
      info.textContent = 'Kører forespørgsel…'
      output.setAttribute('aria-busy','true')
      drawTabs()
      try {
        const response = await request(db,'sql',{sql},controller.signal)
        if (disposed) return
        remember(sql,'Udført')
        info.textContent = 'Udført på '+num(response.elapsedMs)+' ms'
        showResult(response.results)
        if (mode!=='plan' && ddl.test(sql) && refresh) await invoke(refresh)
      } catch (error) {
        if (disposed) return
        if (error.name==='AbortError') {
          info.textContent = 'Kørslen blev afbrudt. Kontrollér eventuelle ændringer.'
          return
        }
        remember(sql,'Fejl')
        info.textContent = 'Kørslen mislykkedes'
        const start = original.indexOf(text)
        if (error.position && mode!=='plan' && original===editor().get() && start===original.lastIndexOf(text)) {
          editor().highlightError([...original.slice(0,start)].length + Number(error.position))
        }
        output.replaceChildren(h('div',{class:'sql-error',role:'alert'},
          h('strong','',error.code ? 'SQL-fejl '+error.code : 'Fejl'),
          h('pre','',error.message),error.position && h('small','','Position '+num(error.position))))
      } finally {
        if (!disposed) {
          inFlight = null
          add.disabled = run.disabled = all.disabled = explain.disabled = false
          cancel.hidden = true
          output.removeAttribute('aria-busy')
          drawTabs()
        }
      }
    }
  }

  if (typeof seed === 'string' && seed.trim() && current()?.text !== seed) openTab(seed)
  else if (desk.tabs.length) activate(desk.index,false)
  else openTab(schema && table ? 'SELECT *\nFROM '+relation(schema,table)+'\nLIMIT 100;' : 'SELECT current_database();')

  window.addEventListener('pagehide',persist)
  return () => {
    disposed = true
    inFlight?.abort()
    persist()
    window.removeEventListener('pagehide',persist)
    for (const entry of editors.values()) entry.editor.destroy()
    editors.clear()
  }
}
