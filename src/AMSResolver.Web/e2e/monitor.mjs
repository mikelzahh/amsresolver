import { chromium } from "playwright"
import { readFile } from "node:fs/promises"
import { mkdir, writeFile } from "node:fs/promises"
import assert from "node:assert/strict"

const audit = new URL("../../../verification/", import.meta.url)
await mkdir(audit,{recursive:true})
const browser = await chromium.launch({channel:process.env.CHROME_CHANNEL || "chrome"})
try {
const page = await browser.newPage({viewport:{width:1366,height:768}, timezoneId:"Europe/Moscow"})
page.setDefaultTimeout(4500)
const errors=[], requests=[]
page.on("pageerror", e=>errors.push(e.message))
page.on("console",m=>{if(m.type()==="error" && !m.text().includes("status of 503")) errors.push(m.text())})
const now="2027-01-01T00:15:00+03:00"
await page.clock.setFixedTime(new Date(now))
function channel(code, fields={}) {
  return {channelId:code+"_TEST",direction:"outgoing",inCatalog:true,hasFilter:true,isDisabled:false,configurationConflict:false,
    packages:12,completed:10,dayPackages:5,monthPackages:3,lastPackageAt:"2027-01-01T00:12:00",lastCompletedAt:"2027-01-01T00:11:00",
    packageErrors:0,intakeErrors:0,unresolvedPackageErrors:0,unresolvedIntakeErrors:0,pendingPackages:0,
    monthPackageErrors:0,dayPackageErrors:0,monthIntakeErrors:0,dayIntakeErrors:0,healthStatus:"ok",healthLabel:"В норме",...fields}
}
const mixed=[
  channel(217,{packageErrors:5,unresolvedPackageErrors:1,dayPackageErrors:1,monthPackageErrors:1,healthStatus:"error",healthLabel:"Ошибка обработки"}),
  channel(219,{intakeErrors:7,unresolvedIntakeErrors:2,dayIntakeErrors:2,monthIntakeErrors:2,healthStatus:"error",healthLabel:"Ошибка приёма"}),
  channel(220,{packageErrors:4,intakeErrors:3}),
  channel(222,{pendingPackages:1,pendingIds:["3012"],healthStatus:"warn",healthLabel:"Есть очередь"}),
  channel(223,{direction:"incoming",healthStatus:"disabled",healthLabel:"Не контролируется",isDisabled:true}),
  channel(224,{configurationConflict:true,healthStatus:"warn",healthLabel:"Конфликт настроек"}),
  ...Array.from({length:18},(_,i)=>channel(301+i))]
let channels=mixed, mode="normal"
const incidents=Array.from({length:65},(_,i)=>({id:65-i,checkKey:"queue/217",rule:"M07",openedAt:"2026-12-31T20:00:00Z",lastFailureAt:now,resolvedAt:null,detail:"Проверить очередь нарядов"}))
function data(path,q) {
  const err=mode==="sql"?"Нет связи с SQL":null
  const capturedAt=mode==="stale"?"2026-12-30T00:00:00Z":now
  const item={created:"2027-01-01T00:05:00",reason:"Нет записи справочника",action:"Сверить справочник",detail:"Тестовая запись",resolved:false}
  const filter=x=>!q.get("channel")||q.get("channel")===x.channelId
  switch(path){
    case "/api/status":return {lastSuccess:capturedAt,error:err,pollSeconds:120,isStale:mode==="stale",sourcePollingEnabled:true,openIncidentsCount:65,datagram:{state:"running"},access:{canAddNotes:true,canEditProfiles:false}}
    case "/api/channels":return {snapshot:{capturedAt,sqlNow:now,channels},error:err}
    case "/api/routes":return {routes:[{code:"217",name:"Наряды",channelId:"217_TEST",rules:[]}],error:null}
    case "/api/channel-catalog":return mixed.map((x,i)=>({channelId:x.channelId,contour:i<2?"Тестовый обмен":undefined,title:(["Наряды","Материалы","Трудозатраты","Характеристики ТМЦ","Качество ТМЦ","Склады"][i]??"Справочник "+i),direction:x.direction,dependsOn:i===1?["217_TEST"]:[]}))
    case "/api/delivery-errors":{
      const packages=[{...item,deliveryId:"1001",channelId:"217_TEST"},...(!q.has("openOnly")?Array.from({length:4},(_,i)=>({...item,deliveryId:String(920+i),channelId:"220_TEST",resolved:true})):[])].filter(filter)
      return {packages,evidence:[],total:packages.length,capturedAt,nextBefore:null}}
    case "/api/delivery-errors/wearego":{
      const items=["601","602"].map(id=>({...item,id,channelId:"219_TEST"})).filter(filter)
      return {items,total:items.length,capturedAt,nextBefore:null}}
    case "/api/incidents":return incidents.filter(x=>!q.has("id")||x.id===Number(q.get("id"))).slice(0,q.has("openOnly")?undefined:Number(q.get("limit")??50))
    case "/api/incidents/notes":return {"1":{status:"resolved_manually",author:"Тест",updatedAtUtc:now,comment:"Проверено"}}
    case "/api/incidents/1/activity":return [{action:"investigating",role:"operator",at:now}]
    case "/api/analytics/telemetry":return {startedAt:now,operations:[{operation:"snapshot",count:12,errorCount:0,lastDurationMs:99,p50Ms:82,p95Ms:142,maxMs:150,lastRunAt:now}]}
    case "/api/notifications/status":return {editable:false,status:{configured:false,inMaintenanceWindow:false,reminderMinutes:20,maintenanceWindows:[],deliveredCount:0,pendingCount:0,failedCount:0,destinations:[]}}
    case "/api/history/polls":return [{id:15,rule:"M01",checkKey:"sql-source",observedAt:now,succeeded:true}]
    case "/api/packages":return {packages:[{deliveryId:"1001",created:item.created,hasError:true}],profiles:[],lines:null}
    case "/api/work-orders/trace":return {workOrderId:"715",ambiguous:false,channels:[{channelId:"217_TEST",inSelection:true,selectionError:null,journalError:null,packages:[{deliveryId:"1001",created:item.created,completed:null,launched:null,totalPackages:1,hasError:true}]}]}
    case "/api/analytics/monthly-coverage":return {month:"2027-01",from:"01.01.2027",to:"31.01.2027",cards:[{code:"217",key:"217",channelId:"217_TEST",title:"Наряды",eligible:0,sent:0,missing:0}]}
    case "/api/analytics/error-clusters":
    case "/api/analytics/overview":return {quietChannels:[],errorClusters:[],blockages:[],unresolvedByChannel:{},capturedAt:now}
    case "/api/generation/217_TEST":return {capturedAt:now,candidates:2,sample:["715"],lastDeliveryId:"1001"}
    default:return []
  }
}
await page.route("**/*",async route=>{
  const u=new URL(route.request().url()), path=u.pathname
  if(u.origin!=="http://localhost:4179")return route.abort()
  if(path.startsWith("/api/")){
    requests.push(path+u.search)
    if(mode==="analysisFailure" && path.startsWith("/api/analytics/"))return route.fulfill({status:503,json:{error:"Расчёт недоступен"}})
    if(mode==="offline")return route.fulfill({status:503,json:{error:"Сервис недоступен"}})
    return route.fulfill({json:data(path,u.searchParams)})
  }
  if(path==="/monitor/"||/^\/monitor\/assets\/[\w.-]+$/.test(path)){
    const name=path==="/monitor/"?"index.html":path.slice(9)
    return route.fulfill({body:await readFile(new URL("../dist/"+name,import.meta.url)),contentType:name.endsWith(".css")?"text/css":name.endsWith(".js")?"application/javascript":"text/html; charset=utf-8"})
  }
  return route.fulfill({status:204})
})
const start="http://localhost:4179/monitor/#/overview"
const loc=s=>page.locator(s), shot=name=>page.screenshot({path:new URL(name+".png",audit).pathname.replace(/^\/(.:)/,"$1"),fullPage:false})
const loadStarted=performance.now()
await page.goto(start)
await loc(".channels-table tbody tr").first().waitFor()
const firstRenderMs=Math.round(performance.now()-loadStarted)
await page.evaluate(()=>sessionStorage.setItem("amsr.errors.channel",JSON.stringify("220_TEST")))
if(process.argv.includes("--baseline")) await shot("before")
await loc('.catalog-metrics a').first().click()
await loc(".delivery-errors-table tbody tr").first().waitFor()
const hits=requests.filter(r=>r.startsWith("/api/delivery-errors?"))
assert.ok(hits.length && hits.every(r=>!r.includes("220_TEST")),JSON.stringify(hits))
const rows=loc(".channels-table tbody tr"), search=page.getByLabel("Поиск канала",{exact:true})
const click=async name=>page.getByRole("button",{name,exact:true}).first().click()
const has=async text=>page.getByText(text,{exact:false}).first().waitFor()
const back=async()=>{await page.goBack();await search.waitFor()}
const select=async(label,name)=>page.getByRole("combobox",{name:label,exact:true}).selectOption({label:name})
const go=async path=>{await page.evaluate(hash=>location.hash=hash,"#/"+path);await page.waitForFunction(h=>location.hash==="#/"+h,path)}
const codes=()=>loc(".channels-table tbody .col-code").allTextContents()
const summary=()=>loc(".catalog-metrics dd").allTextContents()
const total=async n=>{
  await loc(".delivery-errors-table tbody tr").first().waitFor()
  assert.equal(await loc(".delivery-errors-table tbody tr").count(),n)
  assert.equal(await loc(".table-foot strong").first().innerText(),String(n))
}
await total(1)
await back()
await has("Доступна")
assert.deepEqual(await summary(),["24","19","2","1","2"])
await search.fill("219")
assert.deepEqual(await codes(),["219"])
await click("Показать в таблице")
assert.deepEqual((await codes()).sort(),["217","219","222","224"])
await select("Состояние канала","С ошибками")
await click("Код")
assert.deepEqual(await codes(),["217","219"])
await click("Код")
assert.deepEqual(await codes(),["219","217"])
await select("Период показателей","За всё время")
assert.deepEqual((await summary()).slice(-2),["1","2"])
await rows.first().locator("a.error-count-pill").click()
await total(2)
assert.ok(requests.at(-1).includes("channel=219_TEST"))
await back()
assert.deepEqual(await codes(),["219","217"])
await page.goForward()
await total(2)
await back()
await select("Период показателей","За последние 24 часа")
await loc(".catalog-metrics a").last().click()
await total(2)
assert.match(requests.at(-1),/wearego\?days=1&openOnly=true/)
await back()
await rows.last().locator(".error-count-pill").click()
await total(1)
assert.match(requests.at(-1),/channel=217_TEST&days=1/)
await back()
await loc(".catalog-metrics a").first().click()
await total(1)
assert.match(requests.at(-1),/delivery-errors\?days=1&openOnly=true/)
await page.getByLabel("Скрыть решённые").uncheck()
await has("923")
assert.equal(await loc(".delivery-errors-table tbody tr").count(),5)
await page.getByRole("tab",{name:"По причинам"}).click()
await has("Повторяющихся ошибок за выбранный период нет.")
await select("Период","Выбрать даты…")
await page.getByLabel("С даты").fill("2026-12-30")
await page.getByLabel("По дату включительно").fill("2027-01-01")
await click("Применить")
await has("Повторяющихся ошибок за выбранный период нет.")
assert.ok(requests.some(r=>r.includes("error-clusters?from=2026-12-30&to=2027-01-01")))
await back()
await click("Сбросить")
await search.fill("222")
await rows.first().getByRole("button",{name:/Пакеты/}).click()
await has("3012")
await page.keyboard.press("Escape")
await loc("dialog[open]").waitFor({state:"detached"})
assert.match(await page.evaluate(()=>document.activeElement?.textContent),/Пакеты/)
await search.fill("")
await page.keyboard.press("Control+k")
await page.getByLabel("Поиск по системе").fill("217")
await page.getByRole("link",{name:/Наряды/}).first().click()
await loc("dialog.package-dialog").waitFor()
await page.keyboard.press("Escape")
await loc("dialog[open]").waitFor({state:"detached"})
await go("incidents")
await has("Инцидент #1")
assert.equal(await loc("tbody tr").count(),65)
await page.getByRole("link",{name:"Инцидент #1",exact:true}).click()
await has("Все открытые")
await has("Отметка оператора")
await page.getByRole("cell",{name:"В работе",exact:true}).waitFor()
await has("Открыт")
assert.equal(await loc("table[aria-label=Инциденты] tbody tr").count(),1)
await page.getByRole("tab",{name:"Уведомления"}).click()
await has("Окна обслуживания не заданы")
await page.getByRole("tab",{name:"Скорость проверок"}).click()
await has("Общий опрос каналов")
assert.equal(await loc("#telemetry tbody tr td").nth(5).innerText(),"142")
mode="analysisFailure"
await go("analytics")
await has("Данные недоступны.")
assert.doesNotMatch(await loc("main").innerText(),/не обнаружено|не выявлено/)
await go("delivery-errors?tab=grouped")
await has("Данные недоступны.")
assert.doesNotMatch(await loc("main").innerText(),/за выбранный период нет/)
mode="normal"
await go("work-order")
await page.getByLabel(/Номер наряда в AMOS/).fill("WO-715")
await click("Проверить обмен")
await has("Получение не подтверждено")
await has("1001")
await go("coverage")
await has("Нет ожидаемых записей")
assert.ok(!(await loc("main").innerText()).includes("100%"))
await go("channels?generation=217_TEST")
await click("Зафиксировать до запуска")
await has("Примеры документов")
await go("overview")
await search.waitFor()
const refresh=async()=>{const req=page.waitForResponse(r=>r.url().endsWith("/api/channels"));await click("Обновить данные");await req;await page.evaluate(()=>new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r))))}
for (const state of ["offline","sql","stale","normal"]) {
  mode=state;await refresh()
  if(mode==="normal")await has("В норме")
  else {await has("Данные устарели");assert.equal((await summary())[1],"—");assert.equal((await codes()).length,24)}
}
for(const [list,count] of [[[mixed[2]],0],[[mixed[1]],1],[[mixed[3]],1],[[mixed[4]],0],[[mixed[5]],1],[[channel(707)],0],[[],0]]) {
  channels=list;await refresh()
  assert.equal((await codes()).length,list.length)
  assert.equal(await loc(".attention-card").count(),count)
}
const timing=[]
channels=Array.from({length:500},(_,i)=>channel(1000+i))
for(let i=0;i<5;i++){
 const begin=performance.now()
 await refresh()
 await rows.nth(499).waitFor()
 timing.push(Math.round(performance.now()-begin))
}
channels=mixed;await refresh()
await select("Период показателей","За текущий месяц")
await click("Сбросить сортировку")
await loc("#channels .table-scroll").evaluate(el=>el.scrollTop=180)
await page.waitForFunction(()=>history.state?.tableScroll>=175)
await loc(".catalog-metrics a").first().click()
await total(1)
await back()
assert.ok(await loc("#channels .table-scroll").evaluate(el=>el.scrollTop>=175))
await loc("#channels .table-scroll").evaluate(el=>el.scrollTop=0)
const widths=[[1920,1080],[1600,900],[1440,900],[1366,768],[1280,720],[1024,768],[768,1024],[390,844]]
const checks=[], overflow=[]
async function layout(name,width,height,scale=1){
  await page.setViewportSize({width:Math.floor(width/scale),height:Math.floor(height/scale)})
  await page.evaluate(()=>window.scrollTo(0,0))
  const result=await page.evaluate(()=>{
    const table=document.querySelector(".channels-table")?.parentElement
    return {extra:document.documentElement.scrollWidth-innerWidth,table:table?table.scrollWidth-table.clientWidth:0}
  })
  const info={name,width,height,scale,...result}
  checks.push(info)
  if(result.extra>1||result.table>1)overflow.push(info)
}
for(const [w,h] of widths)await layout("overview",w,h)
for(const scale of [1.25,1.5])await layout("overview",1366,768,scale)
for(const [path,ready] of Object.entries({
  overview:".channels-table tbody .col-code",incidents:"tbody tr",coverage:".coverage-card",analytics:".catalog-metrics",
  "delivery-errors?tab=packages&openOnly=1":".delivery-errors-table","delivery-errors?tab=wearego&openOnly=1":".delivery-errors-table",
  "work-order?wono=WO-715":".work-order-table",history:"table[aria-label='История опросов']",settings:"table[aria-label='Настройки профиля']",
  "channels?generation=217_TEST":".step-badge"
})){
 await go(path)
 await loc(ready).first().waitFor()
 await page.evaluate(()=>new Promise(r=>requestAnimationFrame(()=>requestAnimationFrame(r))))
 const name=path.includes("wearego")?"intake":path.split("?")[0]
 for(const [w,h] of [widths[0],widths[3],widths[7]]){
   await layout(name,w,h)
   await shot(name+"-"+w)
   if (name==="overview" && w===390) {
     await loc(".channels-table").evaluate(el=>window.scrollBy(0,el.getBoundingClientRect().top-54))
     await shot("catalog-390")
   }
 }
}
console.log({firstRenderMs,timing,errors,overflow})
await writeFile(new URL("browser.json",audit),JSON.stringify({browser:browser.version(),firstRenderMs,timing,checks,errors,overflow},null,2))
assert.deepEqual(errors,[])
assert.deepEqual(overflow,[])
} finally { await browser.close() }
