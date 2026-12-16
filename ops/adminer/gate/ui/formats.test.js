import test from 'node:test'
import assert from 'node:assert/strict'
import {connectionText,formats,profile} from './formats.js'

const dev={id:'dev',host:'mercanlink-db.mercantec.tech',port:20543,database:'appdb'}
const prod={...dev,id:'prod',port:20544}
const lab={id:'lab-123',host:'pg-lab.mercantec.tech',port:20434,database:'lab_example'}
const demo={id:'demo',host:'pg-demo.mercantec.tech',port:20432,database:'pg_demo'}
const password=' a;"=å\'@%/# +?&|$!'
const ca='C:\\Min mappe\\Postgres (lokal)\\ca.crt'
const credentials={user:'student_example',password}
const settings={...credentials,ca}
const render=(type,db=dev,opts=settings)=>connectionText(type,db,opts)

test('Only authorized DEV editors start in the shared migration role',()=>{
  for(const f of Object.keys(formats)){
    const opts={...credentials,canEdit:true}
    assert.match(render(f,dev,opts),/ml_owner/)
    for(const db of [prod,demo,lab])assert.doesNotMatch(render(f,db,opts),/ml_owner/)
    assert.doesNotMatch(render(f,dev,credentials),/ml_owner/)
  }
})

test('All nine formats use the personal login and public endpoint, never a service account',()=>{
  assert.equal(Object.keys(formats).length,9)
  for(const db of [dev,prod,demo,lab]){
    assert.equal(profile(db).user,'')
    for(const f of Object.keys(formats)){
      const text=render(f,{...db,user:'ml_web_example'},credentials)
      for(const field of [db.host,db.port,db.database,credentials.user])assert.ok(text.includes(field),f)
      assert.doesNotMatch(text,/ml_web_|ml-dev|ml-prod|15432|25432|demo_user|DIT_BRUGERNAVN|DIN_ADGANGSKODE/)
      const template=connectionText(f,db)
      assert.match(template,/DIT_BRUGERNAVN/)
      if(f!=='psql')assert.match(template,/DIN_ADGANGSKODE/)
    }
  }
})
test('Private hosts default to TLS with channel binding and no certificate file',()=>{
  for(const db of [dev,prod,demo]){
    assert.equal(profile(db).system,false)
    assert.equal(profile(db).ca,db===demo?'pg-demo-ca.crt':'mercanlink-ca.crt')
    checkRequire(db,credentials)
    checkRequire(db,{...credentials,ca:'   '})
  }
})
function checkRequire(db,opts){
  for(const f of Object.keys(formats)){
    const text=render(f,db,opts)
    assert.doesNotMatch(text,/Root Certificate|sslrootcert|sslfactory|readFileSync|verify-full|VerifyFull/i)
    if(['npgsql','json'].includes(f))assert.match(text,/SSL Mode=Require;Channel Binding=Require;/)
    if(['uri','env','python','psql'].includes(f))assert.match(text,/sslmode=require&channel_binding=require/)
    if(f==='jdbc')assert.match(text,/sslmode=require&channelBinding=require/)
    if(f==='fields')assert.match(text,/SSL mode = require/)
    if(f==='node'){
      assert.match(text,/enableChannelBinding: true/)
      assert.match(text,/ssl: \{ rejectUnauthorized: false \}/)
    }
  }
}
test('Lab and trusted hosts default to system validation with a require-only alternative',()=>{
  for(const db of [lab,...[dev,prod,demo].map(d=>({...d,systemTrust:true}))]){
    assert.deepEqual(profile(db),{user:'',ca:'',lab:db===lab,system:true})
    for(const f of Object.keys(formats)){
      const text=render(f,db,settings)
      assert.doesNotMatch(text,/readFileSync|Root Certificate=|ca\.crt|rejectUnauthorized: false/)
      if(['npgsql','json'].includes(f))assert.match(text,/SSL Mode=VerifyFull;/)
      if(['uri','env','python','psql'].includes(f))assert.match(text,/sslmode=verify-full&sslrootcert=system/)
      if(f==='jdbc')assert.match(text,/sslmode=verify-full&sslfactory=org\.postgresql\.ssl\.DefaultJavaSSLFactory/)
      if(f==='fields')assert.match(text,/SSL mode = verify-full\nRoot certificate = Systemets CA-lager/)
      if(f==='node')assert.match(text,/rejectUnauthorized: true/)
    }
    checkRequire(db,{...settings,requireOnly:true})
  }
})
test('Choosing the private CA enables full validation for every format',()=>{
  for(const db of [dev,prod,demo]){
    for(const f of Object.keys(formats)){
      const text=render(f,db,settings)
      assert.doesNotMatch(text,/channel_binding=require|channelBinding=require|rejectUnauthorized: false/)
      if(['npgsql','json'].includes(f))assert.match(text,/SSL Mode=VerifyFull;Root Certificate=/)
      if(['uri','env','python','psql','jdbc'].includes(f))assert.match(text,/sslmode=verify-full&sslrootcert=C%3A%5CMin%20mappe/)
      if(f==='fields')assert.ok(text.includes('SSL mode = verify-full\nRoot certificate = '+ca))
      if(f==='node')assert.ok(text.includes('rejectUnauthorized: true, ca: readFileSync('+JSON.stringify(ca)))
    }
  }
})
test('Npgsql doubles embedded quotes, JSON preserves exact string and Windows paths',()=>{
  const text=render('npgsql')
  assert.ok(text.includes('Password="'+password.replaceAll('"','""')+'";'))
  assert.ok(text.includes('Root Certificate="'+ca+'";'))
  assert.equal(JSON.parse(render('json')).ConnectionStrings.Postgres,text)
})
test('URI, .env, Python and JDBC round-trip reserved characters without option injection',()=>{
  const uri=render('uri')
  const parsed=new URL(uri)
  assert.equal(decodeURIComponent(parsed.password),password)
  assert.equal(parsed.searchParams.get('sslrootcert'),ca)
  assert.equal(parsed.searchParams.get('sslmode'),'verify-full')
  assert.equal(JSON.parse(render('env').slice('DATABASE_URL='.length)),uri)
  assert.ok(render('python').includes(JSON.stringify(uri)))
  const jdbc=new URL(render('jdbc').slice(5))
  assert.equal(jdbc.searchParams.get('password'),password)
  assert.equal(jdbc.searchParams.get('sslrootcert'),ca)
  assert.ok(render('node').includes(JSON.stringify(password)))
})
test('psql prompts without sending the password as a command argument',()=>{
  for(const db of [dev,prod,demo,lab]){
    for(const opts of [credentials,settings,{...credentials,requireOnly:true}]){
      const cmd=render('psql',db,opts)
      assert.ok(cmd.startsWith('psql -W "postgresql://student_example@'))
      assert.equal(cmd,render('psql',db,{...opts,password:'another'}))
      assert.doesNotMatch(cmd,/DIN_ADGANGSKODE/)
    }
  }
  const special=render('psql',dev,{...credentials,user:'a@"$!?&'})
  assert.ok(special.startsWith('psql -W "postgresql://a%40%22%24%21%3F%26@'))
})
