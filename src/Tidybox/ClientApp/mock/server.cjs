// Tidybox giả để xem thử giao diện: trả bản build trong wwwroot và API với thư bịa, không đụng Gmail hay dữ liệu thật.
// Chạy: npm run build, rồi node mock/server.cjs [cổng], mở http://127.0.0.1:5199. Trạng thái khác: thêm many, empty, error hoặc slow sau cổng.
const http=require('http'),fs=require('fs'),path=require('path'),T=require('./mail.cjs')
const root=path.resolve(__dirname,'../../wwwroot'),port=+process.argv[2]||5199
const CATS=['Quan trọng','Công việc','Hoá đơn','Thuê bao','Đơn hàng','Bản tin','Quảng cáo','Rác','Bảo mật','Mạng xã hội','Khác']
const now=()=>Date.now(),iso=ms=>new Date(ms).toISOString(),MIN=6e4,DAY=864e5
let S
function reset(mode='normal'){
 const many=mode==='many',none=mode==='empty',n=none?0:many?612:112
 const em=['ca-nhan@example.com',many?'phong-ke-toan-chi-nhanh-mien-trung@example.com':'cong-ty@example.com','cua-hang@example.com','gia-dinh@example.com','du-an@example.com']
 S={mode,delay:mode==='slow'?1500:0,calls:[],auto:false,ai:true,aiAcc:[1,0,1,1,1],nextId:100,
 accounts:none?[]:em.map((email,i)=>({id:'a'+i,email,status:i===4?'NeedsReauth':'Connected',connectedAtUtc:iso(now()-90*DAY),lastSyncAtUtc:iso(now()-(i===4?2*DAY:14e3)),syncError:i===2?'Gmail trả lỗi 503 ba lần liền':null,gapFromUtc:i===1?iso(now()-9*DAY):null,gapToUtc:i===1?iso(now()-7*DAY):null,inboxUnread:i===4?null:[42,18,87,9][i],rulesPaused:i===2,rulesHeld:i===2?230:0,oldMail:i===3?'loading':'loaded'})),
 mails:Array.from({length:n},(_,i)=>{const k=i*7%33,t=T[k];return{jobId:i+1,accountId:'a'+[0,2,1,0,3,2,4,1,0,2][(i*3+k)%10],gmailId:'g'+i,receivedUtc:iso(now()-(24+i*23)*MIN),from:t[0],subject:t[1],snippet:t[2],category:t[3]||null,confidence:t[4]?(t[4]-i%6)/100:null,reason:t[5]||null,failed:!t[3],refused:i===5,current:null}}),
 rules:none?[]:[['Cảnh báo đăng nhập','Bảo mật',{subjectContains:'đăng nhập, mã xác minh',markImportant:true,noAi:true}],['Tiền điện, nước, internet','Hoá đơn',{domainPattern:'nuoc-song-lam.example, internet-pho-co.example',markImportant:true}],['Trường của con','Quan trọng',{domainPattern:'binh-minh.example',accountIds:['a3']}],['Thư dự án kho','Công việc',{combinator:'Or',fromPattern:'*@hai-dang.example',subjectContains:'nghiệm thu',accountIds:['a1','a4']}],['Đơn hàng sách và gốm','Đơn hàng',{domainPattern:'nha-sach.example'}],['Bản tin đã đăng ký','Bản tin',{listIdPattern:'news.vuon-nha.example',hasUnsubscribe:true,markRead:true}],['Trúng thưởng, vay nhanh','Rác',{subjectRegex:'^(Hồ sơ|Phần quà).*(duyệt|nhận)',enabled:false}]].map(([name,category,o],i)=>({id:i+1,priority:i+1,isTemplate:i===0,name,enabled:true,accountIds:[],combinator:'And',fromPattern:null,domainPattern:null,subjectContains:null,subjectRegex:null,listIdPattern:null,hasUnsubscribe:null,category,markRead:false,markImportant:false,noAi:false,...o})),
 services:[['nuoc-song-lam.example','Nước Sông Lam',0,'Seed'],['ngan-hang-lua.example','Ngân hàng Lúa',1,'Seed'],['nha-sach.example','Nhà sách Bến Tre',0,'User'],['bep-que.example','Bếp Quê',0,'Seed']].map(([domain,name,isBank,source])=>({domain,name,isBank:!!isBank,source})),
 actions:none?[]:[['a0','ai',null,'Hub/Bản tin/Bếp Quê',11,9],['a0','ai',null,'Hub/Quảng cáo/Siêu thị Mộc',9,9],['a1','review',null,'Hub/Công việc/Hải Đăng',4,12],['a2','rule','Bản tin đã đăng ký','Hub/Bản tin/Vườn Nhà',18,40,['UNREAD']],['a3','rule',null,'Hub/Quan trọng/Khác',1,55],['a0','undo',null,'Hub/Rác/Khác',9,200],['a2','preview','Bản tin đã đăng ký','Hub/Bản tin/Vườn Nhà',57,1500,['UNREAD','Label_9']],['a3','same-kind',null,'Hub/Hoá đơn/Khác',5,1560],['a0','user-moved',null,null,2,1700],['a2','service',null,'Hub/Đơn hàng/Gốm Làng Chài',12,2900]].map(([accountId,reason,ruleName,labelPath,count,ago,removed=[]],i)=>({id:99-i,accountId,reason,ruleId:ruleName?6:null,ruleName,labelPath,count,added:[],removed,executedAtUtc:iso(now()-ago*MIN),undoneAtUtc:null,unconfirmed:i===0,canUndo:reason!=='undo'})),
 jobs:none?[]:[{id:1,accountId:'a2',state:'Running',scanned:1240,imported:812},{id:2,accountId:'a3',state:'Queued',fromUtc:null},{id:3,accountId:'a0',state:'Done',scanned:642,imported:118,total:158,matches:[{ruleId:6,ruleName:'Bản tin đã đăng ký',category:'Bản tin',count:149},{ruleId:2,ruleName:'Tiền điện, nước, internet',category:'Hoá đơn',count:9}],aiCandidates:96,aiCalls:5},{id:4,accountId:'a1',state:'Done',scanned:311,total:41,matches:[{ruleId:4,ruleName:'Thư dự án kho',category:'Công việc',count:41}],appliedAtUtc:iso(now()-DAY)},{id:5,accountId:'a3',state:'Done',scanned:74,imported:12},{id:6,accountId:'a4',state:'Failed',scanned:208,imported:208,error:'Tài khoản cần kết nối lại. Kết nối xong thì chạy lượt mới.'}].map(j=>({fromUtc:iso(now()-20*DAY),toUtc:iso(now()),scanned:0,imported:0,error:null,createdAtUtc:iso(now()),finishedAtUtc:null,appliedAtUtc:null,applying:false,matches:[],total:0,aiCandidates:0,aiCalls:0,...j})),
 senders:[{sender:'tin@vuon-nha.example',total:24,byAi:20,groups:[{category:'Bản tin',count:15},{category:'Quảng cáo',count:9}]}]}
}
reset(process.argv[3])
const facets=l=>{const m=new Map;for(const i of l){const c=i.failed?null:i.category;m.set(c,(m.get(c)||0)+1)}return[...m].map(([category,count])=>({category,count})).sort((a,b)=>b.count-a.count)}
const bad=(detail,s=400)=>({s,b:{detail}})
function api(m,u,b){const p=u.pathname.slice(4),q=u.searchParams;let x
 if(S.mode==='error'&&m==='GET')return bad('HTTP 500',500)
 if(p==='/status')return{dataDir:'C:\\Users\\sir\\.tidybox-dev',clientSecretFound:true,clientSecretPath:'C:\\Users\\sir\\.tidybox-dev\\client_secret.json',claudePath:'C:\\Tools\\claude.exe',claudeConfigDir:'C:\\Users\\sir\\.tidybox-dev\\claude',claudeModel:'haiku'}
 if(p==='/categories')return CATS
 if(p==='/accounts')return S.accounts
 if(p==='/accounts/connect')return{url:'https://accounts.google.com/o/oauth2/auth?fake=1'}
 if(x=p.match(/^\/accounts\/(\w+)\/resume-rules/)){S.accounts.find(a=>a.id===x[1]).rulesPaused=false;return null}
 if(p==='/actions')return S.actions
 if(x=p.match(/^\/actions\/(\d+)\/undo/)){const a=S.actions.find(a=>a.id==x[1]);if(!a||a.undoneAtUtc)return bad('Không hoàn tác được',409);a.undoneAtUtc=iso(now());a.canUndo=false;act(a.accountId,'undo',a.labelPath,a.count);return{undone:a.count,skipped:0}}
 if(p==='/ai'&&m==='GET')return{enabled:S.ai,reviewAll:!S.auto,running:false,pausedUntilUtc:null,reason:null,loginFailed:false,callsToday:37,dailyCalls:200,queued:0,ready:0,needsReview:S.mails.length,applied:1840,results:facets(S.mails).filter(f=>f.category).map(f=>({category:f.category,total:f.count*9,sure:f.count*8})),accounts:S.accounts.map((a,i)=>({id:a.id,email:a.email,aiEnabled:!!S.aiAcc[i]})),providers:[{name:'Claude',tool:null,on:true,installed:true,signedIn:true,current:true,restingUntilUtc:null},{name:'Codex',tool:'codex',on:true,installed:true,signedIn:false,current:false,restingUntilUtc:null}]}
 if(p==='/ai/login'&&m==='GET')return{loggedIn:true,email:'ca-nhan@example.com',orgName:null,plan:'max',method:'claude.ai',expiresUtc:null}
 if(p==='/ai/enable'||p==='/ai/disable'){S.ai=p.endsWith('enable');return null}
 if(x=p.match(/^\/ai\/accounts\/a(\d)/)){S.aiAcc[x[1]]=b.enabled;return null}
 if(p.startsWith('/ai/'))return p==='/ai/backfill'?{queued:12}:null
 if(p==='/review'){let l=S.mails.filter(i=>!q.get('accountId')||i.accountId===q.get('accountId'));const c=q.get('category');if(c)l=l.filter(i=>c==='__failed'?i.failed:i.category===c);return{reviewAll:!S.auto,minConfidence:.9,total:S.mails.length,shown:l.length,accuracy:{reviewed:148,agreed:137},facets:facets(S.mails),items:l.slice(+q.get('skip')||0,(+q.get('skip')||0)+Math.min(+q.get('take')||100,500))}}
 if(p==='/review/apply'){if(S.failNext){S.failNext=false;return bad('Gmail không trả lời',502)}const g=new Map;for(const i of b.items){const at=S.mails.findIndex(m=>m.jobId===i.jobId);if(at<0)continue;const[m]=S.mails.splice(at,1),k=m.accountId+'|'+i.category;g.set(k,(g.get(k)||0)+1)}let n=0;for(const[k,c]of g){n+=c;const[a,cat]=k.split('|');act(a,'review','Hub/'+cat+'/Khác',c)}return{applied:n,skipped:b.items.length-n,failed:[]}}
 if(p==='/review/skip'){const n=S.mails.length;S.mails=S.mails.filter(m=>!b.jobIds.includes(m.jobId));return{skipped:n-S.mails.length}}
 if(p==='/review/auto'){S.auto=b.enabled;return null}
 if(p==='/review/second-opinion')return m==='GET'?{running:false,model:'sonnet',jobs:S.mails.length,calls:6,gone:3,callsLeft:163}:{jobs:S.mails.length,calls:6}
 if(p==='/consistency')return{moves:14,pairs:[{from:'Quảng cáo',to:'Bản tin',count:9},{from:'Khác',to:'Thuê bao',count:5}],suggestions:4,senders:S.senders}
 if(p==='/consistency/labels')return{accounts:[{accountId:'a0',labels:['Hub/Rác/Cũ','Hub/Khác/Thử']}],failed:[]}
 if(p==='/consistency/settle')return{moved:14,skipped:0,suggested:4,failed:[]}
 if(p==='/consistency/labels/prune')return{accounts:[],failed:[]}
 if(p.startsWith('/consistency/senders')){S.senders=[];return{ruleId:9,applied:24,skipped:0,failed:[]}}
 if(p==='/resort'&&m==='GET')return S.jobs
 if(p==='/resort'){S.jobs.unshift({id:S.nextId++,...b,state:'Queued',scanned:0,imported:0,error:null,createdAtUtc:iso(now()),finishedAtUtc:null,appliedAtUtc:null,applying:false,matches:[],total:0,aiCandidates:0,aiCalls:0});return null}
 if(x=p.match(/^\/resort\/(\d+)\/(\w+)/)){const j=S.jobs.find(j=>j.id==x[1]);if(x[2]==='cancel'){j.state='Cancelled';return null}j.appliedAtUtc=iso(now());return{applied:j.total,skipped:0,aiQueued:b.useAi?j.aiCandidates:0,aiError:null}}
 if(p==='/rules'&&m==='GET')return S.rules
 if(p==='/rules/suggestions')return S.mode==='empty'?[]:[{domain:'sieu-thi-moc.example',category:'Quảng cáo',count:34}]
 if(p==='/rules/order'){S.rules=b.ids.map((id,i)=>({...S.rules.find(r=>r.id===id),priority:i+1}));return null}
 if(p==='/rules'){const r={...b,id:S.nextId++,priority:S.rules.length+1,isTemplate:false};S.rules.push(r);return r}
 if(x=p.match(/^\/rules\/(\d+)$/)){if(m==='DELETE'){S.rules=S.rules.filter(r=>r.id!=x[1]);return null}const r=S.rules.find(r=>r.id==x[1]);if(S.failNext){S.failNext=false;return bad('Regex không hợp lệ')}return Object.assign(r,b)}
 if(p.match(/^\/rules\/\d+\/preview/))return{id:'p1',total:26,byAccount:{a0:17,a2:9},samples:S.mails.slice(0,4).map(i=>({accountId:i.accountId,receivedUtc:i.receivedUtc,from:i.from,subject:i.subject,currentCategory:'Khác'})),expiresAtUtc:iso(now()+15*MIN)}
 if(p.startsWith('/previews/')){act('a0','preview','Hub/Hoá đơn/Khác',26);return{applied:26,skipped:0,failed:[]}}
 if(p==='/services'){if(m==='GET')return S.services;S.services.push({...b,source:'User'});return null}
 if(x=p.match(/^\/services\/(.+)/)){const d=decodeURIComponent(x[1]);if(m==='DELETE')S.services=S.services.filter(s=>s.domain!==d);else Object.assign(S.services.find(s=>s.domain===d),b);return null}
 return bad('mock thiếu '+m+' '+p,404)
}
function act(accountId,reason,labelPath,count){S.actions.unshift({id:S.nextId++,accountId,reason,ruleId:null,ruleName:null,labelPath,count,added:[],removed:[],executedAtUtc:iso(now()),undoneAtUtc:null,unconfirmed:false,canUndo:reason!=='undo'})}
const TYPE={'.html':'text/html; charset=utf-8','.js':'text/javascript','.css':'text/css','.woff2':'font/woff2','.svg':'image/svg+xml'}
http.createServer((q,r)=>{const u=new URL(q.url,'http://x');let raw='';q.on('data',d=>raw+=d).on('end',()=>{
 const b=raw?JSON.parse(raw):null,json=(s,o)=>{r.writeHead(s,{'Content-Type':'application/json'});r.end(JSON.stringify(o))}
 if(u.pathname==='/__set'){if(b.mode)reset(b.mode);Object.assign(S,b);return json(200,{})}
 if(u.pathname==='/__get')return json(200,S)
 if(u.pathname.startsWith('/api/')){if(q.method!=='GET')S.calls.push([q.method,u.pathname,b]);const o=api(q.method,u,b),d=q.method==='GET'?S.delay:S.wdelay||60;return setTimeout(()=>o&&o.s?json(o.s,o.b):json(200,o),d)}
 let f=path.join(root,u.pathname==='/'?'index.html':u.pathname);if(!fs.existsSync(f)){r.writeHead(404);return r.end()}
 r.writeHead(200,{'Content-Type':TYPE[path.extname(f)]||'application/octet-stream','Content-Security-Policy':"default-src 'self'"});r.end(fs.readFileSync(f))})
}).listen(port,'127.0.0.1',()=>console.log('Tidybox giả: http://127.0.0.1:'+port))
