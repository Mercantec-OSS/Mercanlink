import {h, icon, dialog, field, grid, select, friendly, num, bytes, request, download, toast} from './common.js'

const target = (db, schema, table) => h('div', 'line',
  h('strong', '', friendly(db)),
  h('code', '', table ? schema + '.' + table : schema + ' · alle tabeller'))

export function exportData(db, schema, table) {
  const format = select([['sql','SQL'], ['csv',table ? 'CSV' : 'CSV i en ZIP-fil'], ['json','JSON']], 'sql', 'Filformat')
  const structure = h('input', {type:'checkbox', checked:true})
  const data = h('input', {type:'checkbox', checked:true})
  const choices = h('div','actions',
    h('label','actions',structure,'Tabelstruktur'),
    h('label','actions',data,'Data'))
  const hint = h('p', {class:'muted','aria-live':'polite'})
  function update() {
    choices.hidden = format.value !== 'sql'
    hint.textContent = {
      sql:'Strukturen omfatter kolonner, nøgler, indeks og begrænsninger. Referencer til andre tabeller kræver, at de også findes ved indlæsning.',
      csv:table ? 'Kommaadskilte værdier i UTF-8 med kolonnenavne i første række.' : 'Du får én kommaadskilt CSV-fil pr. tabel i en samlet ZIP-fil.',
      json:table ? 'Du får en liste med ét JSON-objekt pr. række.' : 'Du får et JSON-objekt med en liste af rækker for hver tabel.'
    }[format.value]
  }
  format.onchange = update
  update()
  dialog(table ? 'Eksportér tabel' : 'Eksportér skema',
    [target(db,schema,table),field('Filformat',format),choices,hint],
    async () => {
      const sql = format.value === 'sql'
      if (sql && !structure.checked && !data.checked) throw Error('Vælg tabelstruktur, data eller begge dele.')
      const options = {schema, table:table || '', format:format.value, structure:sql && structure.checked, data:!sql || data.checked}
      const response = await request(db,'export',options)
      const ext = !table && options.format === 'csv' ? 'zip' : options.format
      const name = [db.id,schema,table].filter(Boolean).join('_').replace(/[^\p{L}\p{N}_-]/gu,'_')
      download(await response.blob(), name + '.' + ext)
      toast('Eksporten er klar.')
    },'Hent fil')
}

// Only the visual sample is parsed here. PostgreSQL validates the complete file.
async function sample(file, delimiter) {
  const text = (await file.slice(0,65536).text()).replace(/^\uFEFF/,'')
  const rows = []
  let row = [], value = '', quoted = false
  for (let i=0; i<text.length && rows.length<5; i++) {
    const c = text[i]
    if (c === '"') {
      if (quoted && text[i+1] === '"') { value += '"'; i++ }
      else quoted = !quoted
    } else if (!quoted && c === delimiter) {
      row.push(value); value = ''
    } else if (!quoted && (c === '\r' || c === '\n')) {
      if (c === '\r' && text[i+1] === '\n') i++
      rows.push([...row,value]); row = []; value = ''
    } else value += c
  }
  if (file.size<=65536 && rows.length<5 && (value || row.length)) rows.push([...row,value])
  if (rows.length<2) return null
  const [headers,...body] = rows.map(r => r.slice(0,8).map(v => v.length>60 ? v.slice(0,60)+'…' : v))
  return [h('p','muted','Udsnit af filen · op til 4 rækker og 8 kolonner'),grid(headers,body)]
}

export function importData(db, schema, table, onSuccess) {
  if (!db.canEdit) return toast('Du skal have adgang til at redigere for at importere data.',true)
  if (!table) return toast('Vælg først den tabel, der skal modtage rækkerne.',true)
  const file = h('input',{type:'file',accept:'.csv,text/csv',required:true})
  const delimiter = select([[',','Komma (,)'],[';','Semikolon (;)'],['\t','Tabulator'],['|','Lodret streg (|)']],',','Skilletegn')
  const preview = h('div',{class:'stack','aria-live':'polite'})
  let checked = null
  const {confirm} = dialog('Importér CSV',[
    target(db,schema,table),
    field('CSV-fil',file),
    field('Skilletegn',delimiter),
    h('p','muted','Første række skal indeholde kolonnenavne fra tabellen. Brug UTF-8. Alle rækker kontrolleres før import.'),
    preview
  ],async () => {
    const source = file.files[0]
    if (!source?.size) throw Error('Vælg en CSV-fil med data.')
    const commit = checked?.file === source && checked.delimiter === delimiter.value
    const form = new FormData()
    form.set('schema',schema)
    form.set('table',table)
    form.set('file',source)
    form.set('delimiter',delimiter.value)
    form.set('preview',String(!commit))
    file.disabled = delimiter.disabled = true
    try {
      const result = await request(db,'import',form)
      if (!commit) {
        if (!result.preview || !result.rows) throw Error('Filen indeholder ingen rækker, der kan importeres.')
        const excerpt = await sample(source,delimiter.value)
        const count = num(result.rows) + (result.rows === 1 ? ' række' : ' rækker')
        preview.replaceChildren(h('div','actions',icon('ShieldCheck'),h('strong','',count+' godkendt'),h('span','muted',bytes(source.size))),
          ...(excerpt || []),h('p','warning','Importen tilføjer rækkerne til tabellen. Eksisterende rækker bevares.'))
        checked = {file:source,delimiter:delimiter.value}
        confirm.textContent = 'Importér ' + count
        return false
      }
      toast(num(result.rows) + (result.rows === 1 ? ' række importeret.' : ' rækker importeret.'))
    } finally {
      file.disabled = delimiter.disabled = false
    }
    // Keep an already committed import separate from a potentially failing refresh.
    Promise.resolve().then(() => onSuccess?.()).catch(() => toast('Data er importeret. Genindlæs tabellen.', true))
  },'Kontrollér fil')
  function reset() {
    checked = null
    confirm.textContent = 'Kontrollér fil'
    preview.replaceChildren()
  }
  file.onchange = delimiter.onchange = reset
}
