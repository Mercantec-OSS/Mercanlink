// A target is always taken from the authorized catalogue. Never use tree.user
// or a Docker host here: they describe the web application's own connection.
export function profile(db) {
  const lab=db.id.startsWith('lab-')
  const system=lab || db.systemTrust===true
  const ca=system?'':db.id==='demo'?'pg-demo-ca.crt':'mercanlink-ca.crt'
  return {user:'',ca,lab,system}
}

export const formats = {
  npgsql: ['C# / .NET – Npgsql', 'Brug strengen med Npgsql eller EF Core. Gem den lokalt i User Secrets under ConnectionStrings:Postgres.', 'txt'],
  json: ['.NET – User Secrets / appsettings.json', 'Højreklik på projektet i Visual Studio, og vælg Manage User Secrets. Tilføj Postgres under ConnectionStrings, og læs med GetConnectionString("Postgres").', 'json'],
  uri: ['PostgreSQL – URI', 'Indsæt adressen i en klient med libpq. Brug selve adressen uden psql foran.', 'txt'],
  env: ['.env – DATABASE_URL', 'Indsæt linjen i din lokale .env til en libpq-klient. Føj .env til .gitignore.', 'env.example'],
  psql: ['Terminal – psql', 'Kør kommandoen i PowerShell eller en terminal med psql installeret. Indtast koden, når psql spørger.', 'txt'],
  python: ['Python – psycopg 3', 'Installér med pip install "psycopg[binary]". Kør eksemplet for at se navnet på den tilsluttede database.', 'py'],
  node: ['Node.js – pg', 'Kør npm install pg. Gem som en lokal .mjs-fil, og kør den med Node.js.', 'mjs'],
  jdbc: ['Java – JDBC', 'Brug URL’en med PostgreSQL-driveren til JDBC og DriverManager.getConnection.', 'txt'],
  fields: ['DBeaver / pgAdmin – felter', 'Vælg PostgreSQL. Udfyld felterne enkeltvis, og vælg den viste SSL-tilstand.', 'txt']
}

const encode = value => encodeURIComponent(value).replace(/[!'()*]/g, c=>'%'+c.charCodeAt(0).toString(16).toUpperCase())
const quoted = v => '"'+String(v).replaceAll('"','""')+'"'
const json = JSON.stringify

export function connectionText(format,db,{user='',password='',ca='',requireOnly=false,canEdit=false}={}) {
  const {host,port,database} = db
  const system=profile(db).system && requireOnly!==true
  // The profile suggests a file name. Only an explicit CA selection enables the local file.
  const cert=system || requireOnly===true?'':ca.trim()
  const verify=system || !!cert
  const mode=verify?'verify-full':'require'
  const trust=verify?'&sslrootcert='+encode(system?'system':cert):'&channel_binding=require'
  // Keep DEV migrations under the same owner and default grants as the web editor.
  const options=db.id==='dev'&&canEdit===true?'-c role=ml_owner':''
  const queryOptions=options?'&options='+encode(options):''
  const name=user.trim() || 'DIT_BRUGERNAVN'
  const pass=password || 'DIN_ADGANGSKODE'
  const uri=withCode=>'postgresql://'+encode(name)+(withCode?':'+encode(pass):'')+'@'+host+':'+port+'/'+encode(database)
    +'?sslmode='+mode+trust+queryOptions
  switch(format){
    case 'npgsql':
    case 'json': {
      const conn='Host='+host+';Port='+port+';Database='+quoted(database)+';Username='+quoted(name)+';Password='+quoted(pass)
        +';SSL Mode='+(verify?'VerifyFull;':'Require;Channel Binding=Require;')+(cert?'Root Certificate='+quoted(cert)+';':'')
        +(options?'Options='+quoted(options)+';':'')
      return format==='json'?json({ConnectionStrings:{Postgres:conn}},null,2):conn
    }
    case 'uri': return uri(true)
    case 'env': return 'DATABASE_URL="'+uri(true)+'"'
    // Keep the password out of process arguments and shell history.
    case 'psql': return 'psql -W "'+uri(false)+'"'
    case 'jdbc': return 'jdbc:postgresql://'+host+':'+port+'/'+encode(database)+'?sslmode='+mode+
      (system?'&sslfactory=org.postgresql.ssl.DefaultJavaSSLFactory':cert?'&sslrootcert='+encode(cert):'&channelBinding=require')+
      '&user='+encode(name)+'&password='+encode(pass)+queryOptions
    case 'python': return [
      'import psycopg','','with psycopg.connect('+json(uri(true))+') as db:',
      '    print(db.execute("SELECT current_database()").fetchone()[0])'
    ].join('\n')
    case 'node': return [
      'import { Client } from "pg";',
      ...(cert?['import { readFileSync } from "node:fs";']:[]),'',
      'const db = new Client({',
      '  host: '+json(host)+', port: '+port+',',
      '  database: '+json(database)+', user: '+json(name)+',',
      '  password: '+json(pass)+',',
      ...(options?['  options: '+json(options)+',']:[]),
      '  enableChannelBinding: true,',
      ...(!verify?['  // TLS krypterer forbindelsen uden at kontrollere serverens identitet.']:[]),
      '  ssl: { rejectUnauthorized: '+verify+(cert?', ca: readFileSync('+json(cert)+', "utf8")':'')+' }',
      '});','','await db.connect();','try {','  console.log((await db.query("SELECT current_database()")).rows);',
      '} finally {','  await db.end();','}'
    ].join('\n')
    case 'fields': return [
      ['Host',host],['Port',port],['Database',database],['Username',name],['Password',pass],
      ['SSL mode',mode],...(verify?[['Root certificate',system?'Systemets CA-lager':cert]]:[]),
      ...(options?[['Options',options]]:[])
    ].map(([label,v])=>label+' = '+v).join('\n')
    default: throw Error('Ukendt format.')
  }
}
