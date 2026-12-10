// Kiểm thử chỉ đọc trên MAIN local. Nhận thông tin ba phiên QA qua stdin.
// Node.js 22+ và Chrome. Mỗi ca rate limit dừng ngay sau phản hồi 429 đầu tiên.
const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');
const { randomUUID } = require('node:crypto');
const { mkdtempSync, readFileSync } = require('node:fs');
const { tmpdir } = require('node:os');
const { join } = require('node:path');

const site = 'http://localhost:5100';
const gateway = 'http://localhost:5000';
const listPath = '/api/v1/users';
const encode = JSON.stringify;
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));

async function wait(check, message, seconds = 25) {
    const end = Date.now() + seconds * 1000;
    while (Date.now() < end) {
        const value = await check();
        if (value) return value;
        await delay(150);
    }
    throw new Error(message);
}

async function launchChrome() {
    const path = process.env.WALLET_TEST_CHROME || 'C:/Program Files/Google/Chrome/Application/chrome.exe';
    const profile = mkdtempSync(join(tmpdir(), 'jobplatform-admin-users-'));
    const child = spawn(path, ['--headless=new', '--remote-debugging-port=0', '--no-first-run',
        '--user-data-dir=' + profile, 'about:blank'], { windowsHide: true, stdio: 'ignore' });
    let socket;
    try {
        const [port, target] = await wait(() => {
            try { return readFileSync(join(profile, 'DevToolsActivePort'), 'utf8').trim().split(/\r?\n/); }
            catch { return null; }
        }, 'Chrome chưa mở cổng DevTools.');
        socket = new WebSocket('ws://127.0.0.1:' + port + target);
        await new Promise((resolve,reject) => {
            socket.addEventListener('open',resolve,{once:true});
            socket.addEventListener('error',reject,{once:true});
        });
    } catch (error) {
        socket?.close();
        child.kill();
        throw error;
    }

    let next = 0;
    const pending = new Map();
    const sessions = new Map();
    socket.addEventListener('message', ({data}) => {
        const msg = JSON.parse(data);
        if (msg.id) {
            const callback = pending.get(msg.id);
            if (!callback) return;
            pending.delete(msg.id);
            if (msg.error) callback.reject(new Error(msg.error.message));
            else callback.resolve(msg.result);
        } else sessions.get(msg.sessionId)?.(msg.method,msg.params);
    });
    function call(method, params = {}, sessionId) {
        const id = ++next;
        return new Promise((resolve,reject) => {
            pending.set(id,{resolve,reject});
            socket.send(encode({id,method,params,sessionId}));
        });
    }
    return {
        async page() {
            const {browserContextId} = await call('Target.createBrowserContext');
            const {targetId} = await call('Target.createTarget',{url:'about:blank',browserContextId});
            const {sessionId} = await call('Target.attachToTarget',{targetId,flatten:true});
            const command = (method,params) => call(method,params,sessionId);
            const listed = [];
            const events = [];
            let onPause = null, interceptionError = null;
            sessions.set(sessionId,(method,p) => {
                if (method==='Network.requestWillBeSent' && isList(p.request))
                    listed.push(new URL(p.request.url).search);
                if (method==='Network.responseReceived' && new URL(p.response.url).pathname===listPath && p.type==='Fetch')
                    events.push(p.response);
                if (method==='Fetch.requestPaused') {
                    const operation = onPause && isList(p.request) ? onPause(p) :
                        command('Fetch.continueRequest',{requestId:p.requestId});
                    Promise.resolve(operation).catch(ex => { interceptionError = ex; });
                }
            });
            for (const domain of ['Page','Runtime','Network']) await command(domain+'.enable');
            await command('Network.setCacheDisabled',{cacheDisabled:true});
            return {
                listed,events,command,
                async js(expression) {
                    if (interceptionError) throw interceptionError;
                    const response = await command('Runtime.evaluate',{expression,awaitPromise:true,returnByValue:true});
                    if (response.exceptionDetails) throw new Error('Không thực hiện được thao tác Chrome.');
                    return response.result?.value;
                },
                go(path) { return command('Page.navigate',{url:site+path}); },
                async intercept(fn) {
                    onPause = fn;
                    if (!fn) return command('Fetch.disable');
                    await command('Fetch.enable',{patterns:[{urlPattern:gateway+listPath+'*',requestStage:'Request'}]});
                }
            };
        },
        close() { socket.close(); child.kill(); }
    };
}
function isList(request) {
    const url = new URL(request.url);
    return request.method==='GET' && url.origin===gateway && url.pathname===listPath;
}
const has = (page,text) => page.js('document.body.innerText.includes('+encode(text)+')');
const see = (page,text,description=text) => wait(()=>has(page,text),description);
const rows = page => page.js('[...document.querySelectorAll("tbody tr")].map(x=>x.innerText)');
function fill(page,selector,value) {
    return page.js('(()=>{const e=document.querySelector('+encode(selector)+'); e.value='+encode(value)+
        '; e.dispatchEvent(new Event("input",{bubbles:true})); e.dispatchEvent(new Event("change",{bubbles:true}));})()');
}
function button(page,label) {
    return page.js('[...document.querySelectorAll("button")].some(x=>x.innerText.trim()==='+encode(label)+'&&!x.disabled)');
}
function click(page,label) {
    return page.js('[...document.querySelectorAll("button")].find(x=>x.innerText.trim()==='+encode(label)+'&&!x.disabled).click()');
}
const auth = page => page.js('JSON.parse(localStorage.getItem("jp_auth"))');
async function login(page, credential, role) {
    await page.go('/login');
    await wait(()=>page.js('!!document.querySelector("form input[type=password]")'),'Thiếu form đăng nhập.');
    await fill(page,'form input',credential.email);
    await fill(page,'form input[type=password]',credential.password);
    await click(page,'Đăng nhập');
    const session=await wait(()=>auth(page),'Không đăng nhập được vai trò kiểm thử.');
    assert.equal(session.Role,role);
    return session.Token;
}
function request(path,token,method='GET') {
    const headers = {Origin:site};
    if (token) headers.Authorization = 'Bearer ' + token;
    return fetch(gateway+path,{method,headers});
}
async function expect(path,token,status,method='GET') {
    const response=await request(path,token,method);
    assert.equal(response.status,status,method+' '+new URL(path,gateway).pathname);
    return response;
}
async function exhaust(token) {
    for (let i=0;i<101;i++) {
        const response=await request('/api/v1/users/me',token);
        if (response.status===429) return response;
        assert.equal(response.status,200);
        await response.arrayBuffer();
    }
    throw new Error('Không gặp giới hạn MAIN trong 101 yêu cầu.');
}
async function checkErrorState(page) {
    await page.intercept(p=>page.command('Fetch.fulfillRequest',{
        requestId:p.requestId,responseCode:502,
        responseHeaders:[{name:'Access-Control-Allow-Origin',value:site}]
    }));
    await click(page,'Tìm kiếm');
    await see(page,'Không tải được danh sách người dùng.');
    assert.equal(await has(page,'0 tài khoản'),false);
    assert.equal(await has(page,'Không tìm thấy người dùng phù hợp'),false);
    assert(await button(page,'Thử lại'));
    await page.intercept(null);
    const before=page.listed.length;
    await click(page,'Thử lại');
    await wait(async()=> (await rows(page)).length>0,'Thử lại sau 502 chưa tải được danh sách.');
    assert.equal(page.listed.length,before+1);
    console.log('PASS lỗi tải không hiển thị dữ liệu rỗng, Thử lại gửi một GET.');
}
async function checkSearchAndPagination(page,qaEmail) {
    await fill(page,'#users-search',qaEmail);
    await fill(page,'#users-role','Employer');
    await fill(page,'#users-status','Active');
    let paused;
    await page.intercept(async p=>{ paused=p; });
    const before=page.listed.length;
    await page.js("(()=>{const b=[...document.querySelectorAll('button')].find(x=>x.innerText.trim()==='Tìm kiếm');for(let i=0;i<4;i++)b.click();})()");
    await wait(()=>paused,'Không nhận được GET khi tìm kiếm.');
    await delay(250);
    assert.equal(page.listed.length,before+1);
    assert.equal(await button(page,'Tìm kiếm'),false);
    await page.command('Fetch.continueRequest',{requestId:paused.requestId});
    await wait(async()=> (await rows(page)).length===1,'Tìm kiếm/lọc không trả về đúng một dòng.');
    await see(page,qaEmail,'Không tìm thấy tài khoản QA theo email.');
    const query=new URLSearchParams(page.listed.at(-1));
    assert.equal(query.get('search'),qaEmail);
    assert.equal(query.get('role'),'Employer');
    assert.equal(query.get('status'),'Active');
    await page.intercept(null);

    await page.intercept(p=>{
        // MAIN có ít bản ghi. Dùng API thật với pageSize=2 để tạo nhiều trang mà không thêm tài khoản.
        const url=new URL(p.request.url);
        url.searchParams.set('pageSize','2');
        return page.command('Fetch.continueRequest',{requestId:p.requestId,url:url.href});
    });
    await click(page,'Xóa lọc');
    await wait(()=>button(page,'Tiếp'),'Không tải được trang đầu.');
    const first=await rows(page);
    assert.equal(first.length,2);
    await click(page,'Tiếp');
    await see(page,'Trang 2 /');
    assert.notDeepEqual(await rows(page),first);
    await click(page,'Trước');
    await see(page,'Trang 1 /');
    assert.deepEqual(await rows(page),first);
    await page.intercept(null);
    console.log('PASS tìm kiếm nhanh chỉ một GET, lọc Employer/Active, trang 1 → 2 → 1 qua API thật.');
}
async function main() {
    const credentials=JSON.parse(readFileSync(0,'utf8'));
    for(const role of ['Employer','Freelancer']) assert.match(credentials[role].email,/^qa-main-/i);
    const config=await(await fetch(site+'/appsettings.json')).json();
    assert.equal(config.GatewayUrl,gateway);
    const chrome=await launchChrome();
    try {
        const admin=await chrome.page(), employer=await chrome.page(), freelancer=await chrome.page();
        const adminToken=await login(admin,credentials.Admin,'Admin');
        const qaToken=await login(employer,credentials.Employer,'Employer');
        const freelanceToken=await login(freelancer,credentials.Freelancer,'Freelancer');
        await expect(listPath,null,401);
        await expect(listPath,qaToken,403);
        await expect(listPath+'/00000000-0000-0000-0000-000000000001/lock',qaToken,403,'PUT');
        const all=await expect(listPath,adminToken,200);
        const total=(await all.json()).totalItems;
        assert(total>2);
        await employer.go('/admin/users');
        await see(employer,'Bạn không có quyền truy cập trang này (403).');
        for (const [page,token] of [[employer,qaToken],[freelancer,freelanceToken]]) {
            assert.equal((await (await expect('/api/v1/wallet/me',token,200)).json()).canTopUp,true);
            await page.go('/soon/vi');
            await wait(()=>page.js('!!document.querySelector("#wallet-amount")'),'Thiếu form nạp QA.');
        }
        const staff=await (await expect('/api/v1/wallet/me',adminToken,200)).json();
        assert.equal(staff.canTopUp,false);
        await admin.go('/soon/vi');
        await see(admin,'Tài khoản này chưa được cấp quyền nạp tiền mô phỏng.');
        assert.equal(await admin.js('!!document.querySelector("#wallet-amount")'),false);
        await admin.go('/admin/users');
        await see(admin,total+' tài khoản');
        assert.equal((await rows(admin)).length,Math.min(total,10));
        assert.equal(admin.listed.length,1);
        console.log('PASS Admin tải '+total+' tài khoản qua một GET; phân quyền và hai form Wallet QA đúng.');

        await checkSearchAndPagination(admin,credentials.Employer.email);
        await checkErrorState(admin);

        if (credentials.ContractId) {
            const id=credentials.ContractId;
            assert.match(id,/^[0-9a-f-]{36}$/i);
            await expect('/api/v1/contracts/'+id,qaToken,200);
            await expect('/api/v1/disputes?contractId='+id,qaToken,200);
            await expect('/api/v1/escrow/'+id,qaToken,200);
            console.log('PASS đọc Contract, Dispute và Escrow/Deposit trên hợp đồng QA.');
        }

        const qaLimit=await exhaust(qaToken);
        const retry=Number(qaLimit.headers.get('retry-after'));
        assert(retry>=1 && retry<=60);
        assert.match(qaLimit.headers.get('access-control-expose-headers')||'',/retry-after/i);
        assert.match((await qaLimit.json()).error,/thử lại/i);
        await expect(listPath,adminToken,200);
        await expect('/api/v1/wallet/me',freelanceToken,200);
        console.log('PASS tài khoản QA nhận 429 riêng; Admin vẫn 200 sau khi QA hết hạn mức.');

        await exhaust(adminToken);
        const before=admin.listed.length;
        await click(admin,'Tìm kiếm');
        await see(admin,'Đã đạt giới hạn yêu cầu.');
        assert.equal(await has(admin,'0 tài khoản'),false);
        assert.equal(await has(admin,'Không tìm thấy người dùng phù hợp'),false);
        assert.equal(await button(admin,'Thử lại'),false);
        const rejected=admin.events.findLast(r=>r.status===429);
        assert(rejected);
        const seconds=Number(Object.entries(rejected.headers).find(([k])=>k.toLowerCase()==='retry-after')?.[1]);
        assert(seconds>=1 && seconds<=60);
        await wait(()=>button(admin,'Thử lại'),'Nút Thử lại không mở sau Retry-After.',seconds+6);
        assert.equal(admin.listed.length,before+1);
        await click(admin,'Thử lại');
        await see(admin,total+' tài khoản');
        assert.equal(admin.listed.length,before+2);
        console.log('PASS 429 thật trên Chrome, Retry-After '+seconds+' giây, không có GET tự động; Thử lại một lần nhận 200.');

    } finally { chrome.close(); }
}
main().catch(error => { console.error(error.message); process.exitCode=1; });
