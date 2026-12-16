import test from 'node:test'
import assert from 'node:assert/strict'
import {connectionText,formats,profile} from './formats.js'

const dev={id:'dev',host:'mercanlink-db.mercantec.tech',port:20543,database:'appdb'}
const prod={...dev,id:'prod',port:20544}
const lab={id:'lab-123',host:'pg-lab.mercantec.tech',port:20434,database:'lab_example'}
const demo={id:'demo',host:'pg-demo.mercantec.tech',port:20432,database:'pg_demo'}
const password=' a;"=å\'@%/# +?&|$!'
const ca='C:\\Min mappe\\Postgres (lokal)\\ca.crt'
const settings={user:'dev_example',password,ca}
const render=(type,db=dev,opts=settings)=>connectionText(type,db,opts)

test('Each format uses the public host, correct port and database',()=>{
  for(const db of [dev,prod,demo,lab]){
    for(const f of Object.keys(formats)){
      const text=render(f,db,{...profile(db),password:''})
      for(const field of [db.host,db.port,db.database])assert.ok(text.includes(field),f)
      assert.doesNotMatch(text,/ml_web_|ml-dev|ml-prod|15432|25432|rejectUnauthorized: false/)
      if(f!=='psql')assert.match(text,/DIN_ADGANGSKODE/)
    }
  }
})
test('Distinct credentials and trust stores per environment',()=>{
  assert.equal(profile(lab).user,lab.database)
  assert.equal(profile(demo).user,'demo_user')
  assert.notEqual(profile(dev).ca,profile(demo).ca)
  assert.equal(profile(prod).user,'')
  assert.match(render('npgsql',lab),/SSL Mode=VerifyFull;/)
  assert.doesNotMatch(render('npgsql',lab),/Root Certificate/)
  assert.match(render('uri',lab),/sslrootcert=system/)
  assert.match(render('jdbc',lab),/DefaultJavaSSLFactory/)
  assert.match(render('node',lab),/rejectUnauthorized: true/)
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
  const cmd=render('psql')
  assert.ok(cmd.startsWith('psql -W "postgresql://dev_example@'))
  assert.equal(cmd,render('psql',dev,{...settings,password:'another'}))
  assert.doesNotMatch(cmd,/DIN_ADGANGSKODE/)
})
