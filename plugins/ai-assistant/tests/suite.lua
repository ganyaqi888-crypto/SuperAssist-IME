local total=0
local function eq(a,b,what) assert(a==b,(what or "").." expected="..tostring(b).." actual="..tostring(a)); total=total+1 end
local function yes(a,what) assert(a,what or ('assertion '..(total+1))); total=total+1 end
local config={model="test-model",baseUrl="https://api.example.test/v1"}
local replies,requests={},{}
host.config={get=function(k)return config[k]end,set=function(k,v)config[k]=v end,keys=function()local t={};for k in pairs(config)do t[#t+1]=k end;return t end}
host.logError=function(_)end
host.http={request=function(method,url,headers,body,timeout)
  requests[#requests+1]={method=method,url=url,headers=headers,body=host.json.decode(body),timeout=timeout}
  return table.remove(replies,1)
end,lastError=function()return "secret should not appear"end}
local function reply(text,finish)
  local data=host.json.decode(text)
  if not (type(data)=="table" and (data.expression or data.analysis)) then text=host.json.encode({analysis="简短分析",reply=text}) end
  replies[#replies+1]={status=200,text=host.json.encode({choices={{message={content=text},finish_reason=finish or "stop"}}})}
end
local C=require("calc")
for _,case in ipairs({{"1+1","2"},{"0.1+0.2","0.3"},{"1/3+1/6","0.5"},{"2^3^2","512"},{"-2^2","-4"},{"(-2)^2","4"},{"2^-3","0.125"},{"200*15%","30"},{"sqrt(144)","12"},{"abs(-2.25)","2.25"},{"（2+3）×4÷2","10"},{"floor(-1.2)","-2"},{"ceil(1.2)","2"},{"1/7","1/7（约 0.142857142857）"},{"999999999999+1","1000000000000"}}) do
  local r,e=C.evaluate(case[1]); yes(r,e);if case[1]=="1/7" then yes(r.text:find("1/7（约 0.142857",1,true)) else eq(r.text,case[2],case[1]) end;yes(r.exact)
end
local r=C.evaluate("sin(pi/2)");yes(not r.exact);eq(tonumber(r.text),1)
for _,bad in ipairs({"1/0","sqrt(-1)","2^101","9999999999999","1+","(1+2","1;os.execute('x')","load('return 3')()","foo(3)","1 2","1e10",string.rep("(",40).."1"..string.rep(")",40),string.rep("-",40).."1","0.123456789012"})do
  local v,e=C.evaluate(bad);eq(v,nil,bad);yes(type(e)=="string")
end
-- Differential rational arithmetic, deterministic seed; integer values kept small.
math.randomseed(20261209)
for i=1,300 do
  local a,b,c,d=math.random(-1000,1000),math.random(1,100),math.random(-1000,1000),math.random(1,100)
  local v=C.evaluate("("..a.."/"..b..")+("..c.."/"..d..")")
  yes(v and v.exact and math.abs(v.value-(a*d+c*b)/(b*d))<1e-10,"rational differential "..i)
end
local A=require("api")
eq(A.endpoint(),"https://api.example.test/v1/chat/completions")
config.baseUrl="https://api.example.test/v1/chat/completions/";eq(A.endpoint(),"https://api.example.test/v1/chat/completions")
for _,bad in ipairs({"http://x/v1","https://name:secret@x/v1","https://x/v1?key=x","https://x/a b"})do config.baseUrl=bad;eq(A.endpoint(),nil)end
config.baseUrl="https://api.example.test/v1"
local req=A.build({});eq(req.temperature,nil);eq(req.stream,false);eq(req.reasoning_effort,nil)
config.thinkingMode="on";eq(A.build({}),nil)
for _,protocol in ipairs({"reasoning_effort","thinking","enable_thinking"})do
  config.thinkingProtocol=protocol; config.thinkingMode="on";req=A.build({})
  if protocol=="reasoning_effort" then eq(req.reasoning_effort,"medium") elseif protocol=="thinking" then eq(req.thinking.type,"enabled") else eq(req.enable_thinking,true)end
  config.thinkingMode="off";req=A.build({})
  if protocol=="reasoning_effort" then eq(req.reasoning_effort,"none") elseif protocol=="thinking" then eq(req.thinking.type,"disabled") else eq(req.enable_thinking,false)end
end
config.thinkingMode="default";config.maxTokens="128";req=A.build({});eq(req.max_completion_tokens,128);config.maxTokens="abc";eq(A.build({}),nil);config.maxTokens=nil
local content="当然，可以。\n解释：2+2=4\n---\n注：这是说明\n```lua\nreturn 4\n```"
eq(A.extract({choices={{message={content=content}}}}),content)
eq(A.extract({choices={{message={content={{type="text",text="甲"},{type="text",text="乙"}}}}}}),"甲\n乙")
eq(A.extract({choices={{message={content="<think>private</think>\n4"}}}}),"4")
eq(A.extract({choices={{message={content="<think>incomplete"}}}}),nil)
eq(A.extract({choices={{message={content="partial"},finish_reason="length"}}}),nil)
eq(A.extract({choices={{message={reasoning_content="thinking",content=""}}}}),nil)
eq(A.extract({choices={}}),nil)
local p=loadPlugin();p.getSettingsSchema()
local function act(a) p.onPanelAction(a);return p.getPanelState("")end
local function inp(t)p.onPanelInput(t);return p.getPanelState("")end
local function has(ui,text)for _,n in ipairs(ui)do if (n.value or n.label or ""):find(text,1,true)then return true end end return false end
p.getPanelState("1+1");act("skill:calc");local n=#requests;local st=act("run");yes(st.items[1].text:find("= 2",1,true));eq(#requests,n)
act("skill:chat");inp("计算 2+2 并解释原因");reply(content);st=act("run");eq(st.items[1].text,content)
local sent=requests[#requests].body.messages;eq(sent[1].role,"system");eq(sent[2].role,"user");eq(sent[2].content,"计算 2+2 并解释原因");yes(sent[1].content:find("独立问答",1,true))
act("next");inp("为什么？");reply("因为加法");act("run");sent=requests[#requests].body.messages;eq(#sent,4);eq(sent[3].role,"assistant");eq(sent[3].content,content)
act("skill:translate");inp("你好吗？");reply("How are you?");act("run");sent=requests[#requests].body.messages;eq(#sent,2);yes(sent[1].content:find("文字变换",1,true))
act("skill:chat");inp("failed");replies[#replies+1]={status=401,text="secret"};st=act("run");eq(#st.items,0);yes(has(st.ui,"401"));yes(not has(st.ui,"secret"))
reply("ok");act("run");sent=requests[#requests].body.messages;eq(#sent,6,"failed turn not committed")
act("clear");inp("fresh");reply("fresh answer");act("run");eq(#requests[#requests].body.messages,2)
config.model="other-model";reply("fresh model");act("run");eq(#requests[#requests].body.messages,2)
act("copyEditor");st=inp("changed copied answer");yes(not has(st.ui,"changed copied answer"));yes(has(st.ui,"fresh model"))
act("newSkill");act("editName");inp("我的客服");act("editPrompt");inp("先总结客户诉求，再拟定回复。");st=act("saveSkill");yes(has(st.ui,"我的客服"));yes(config.skills_v1:find("我的客服",1,true))
local saved=host.json.decode(config.skills_v1);local custom=saved[#saved];eq(custom.mode,"answer")
act("editSkill");act("mode");act("memory");act("saveSkill");saved=host.json.decode(config.skills_v1);eq(saved[#saved].mode,"rewrite");eq(saved[#saved].memory,false)
act("editSkill");act("deleteSkill");yes(#host.json.decode(config.skills_v1)==11);act("confirmDelete");eq(#host.json.decode(config.skills_v1),10)
act("skill:calc");inp("总价 200 元打八折");reply('{"expression":"200*0.8","assumptions":"八折为原价80%，单位元"}');st=act("propose");eq(#st.items,0);yes(has(st.ui,"核对算式"));st=act("calculateConfirmed");yes(st.items[1].text:find("= 160",1,true))
inp("bad proposal");reply('{"expression":"os.execute(1)","assumptions":""}');st=act("propose");eq(#st.items,0);yes(has(st.ui,"不能执行"))
-- Changed input invalidates a pending mathematical interpretation.
inp("proposal");reply('{"expression":"2+2","assumptions":""}');act("propose");inp("different");st=act("calculateConfirmed");eq(#st.items,0)
config.skills_v1="invalid";st=p.getPanelState("");yes(has(st.ui,"配置损坏"));eq(config.skills_v1,"invalid")
-- Network/response failure cases must never expose stale results or mutate history.
config.skills_v1=nil; p=loadPlugin();p.getPanelState("hello")
for _,status in ipairs({400,401,403,404,429,500,503})do
  replies[#replies+1]={status=status,text='{"error":{"message":"sk-private-do-not-display"}}'}
  st=act("run");eq(#st.items,0);yes(has(st.ui,"HTTP "..status));yes(not has(st.ui,"sk-private"))
end
replies[#replies+1]={status=200,text="<html>wrong endpoint</html>"};st=act("run");eq(#st.items,0)
local before=#requests;st=act("run");eq(#requests,before+1,"no automatic retry");eq(#st.items,0)
config.apiKey="key\nheader";before=#requests;st=act("run");eq(#requests,before);eq(#st.items,0);config.apiKey=nil
config.timeoutSeconds="999";before=#requests;st=act("run");eq(#requests,before);config.timeoutSeconds=nil
-- All eight model-assisted defaults use their own prompt with the correct mode.
for _,s in ipairs(require("skills").defaults()) do
  if s.mode~="calc" then
    act("skill:"..s.id);inp("test skill input");reply("answer:"..s.id);st=act("run")
    eq(st.items[1].text,"answer:"..s.id);yes(requests[#requests].body.messages[1].content:find(s.text,1,true))
  end
end
act("skill:chat");act("clear");config.historyTurns="2"
for i=1,7 do inp("turn "..i);reply("answer "..i);act("run");yes(#requests[#requests].body.messages<=6) end
local sent=requests[#requests].body.messages;eq(sent[2].content,"turn 5");eq(sent[3].content,"answer 5")
st=inp("");before=#requests;st=act("run");eq(#requests,before);eq(#st.items,0)
-- No secret defaults overwritten when Android's keystore is unavailable.
local oldKeys=host.config.keys
host.config.keys=function()return {"skills_v1"}end
local list,why=require("skills").read();eq(list,nil);yes(why:find("解密",1,true))
host.config.keys=oldKeys
-- 0.1.1 UI correction: captured source is always above prompt/skill buttons.
p=loadPlugin();st=p.getPanelState("识别到的输入框原文")
eq(st.ui[1].type,"section");eq(st.ui[1].label,"输入框原文／本轮问题")
eq(st.ui[2].type,"textarea");eq(st.ui[2].key,"host:edit");eq(st.ui[2].value,"识别到的输入框原文")
eq(st.ui[3].label,"技能：自由问答 ▾")
act("skill:calc");st=inp("0.1+0.2");eq(st.ui[2].value,"0.1+0.2");st=act("run");eq(st.ui[2].value,"0.1+0.2")
st=act("next");eq(st.ui[2].value,"");yes(st.ui[2].placeholder:find("点这里",1,true))
-- 0.1.2 native settings cards share storage with the panel, including cards
-- added by Android with ONLY name/text and preserved unknown extra fields.
local S=require("skills")
config.skills_v1=nil;p=loadPlugin()
local schema=p.getSettingsSchema()
eq(schema[1].type,"entries");eq(schema[1].key,"skills_v1")
eq(#S.read(),10);eq(S.read()[10].id,"prompt")
eq(schema[1].defaultValue,nil,"no destructive bulk-reset button")
local defaults=S.read();defaults[1].text="我自己的自由问答规则"
defaults[#defaults+1]={name="我的客服",text="先识别诉求，再回复。",future="preserve"}
config.skills_v1=host.json.encode(defaults)
local normalized=S.read();local nativeId=normalized[11].id
yes(type(nativeId)=="string");eq(normalized[11].mode,"answer");eq(normalized[11].memory,true)
eq(normalized[11].future,"preserve");eq(S.read()[11].id,nativeId)
p=loadPlugin();p.getPanelState("客户要退款")
act("skill:"..nativeId);reply("先确认订单");act("run")
yes(requests[#requests].body.messages[1].content:find("先识别诉求，再回复。",1,true))
st=act("editSkill");yes(has(st.ui,"本技能系统提示词"));yes(has(st.ui,"先识别诉求，再回复。"))
act("mode:rewrite");act("memory");act("editPrompt");inp("只整理客户原文");act("saveSkill")
normalized=S.read();eq(normalized[11].text,"只整理客户原文");eq(normalized[11].mode,"rewrite");eq(normalized[11].memory,false)
-- Native card reorder/edit preserves mode, memory, ID and custom metadata.
local entry=table.remove(normalized,11);table.insert(normalized,1,entry);entry.name="客服整理"
config.skills_v1=host.json.encode(normalized)
eq(S.read()[1].id,nativeId);eq(S.read()[1].mode,"rewrite");eq(S.read()[1].memory,false)
p=loadPlugin();st=p.getPanelState("原文仍在上面");eq(st.ui[2].value,"原文仍在上面")
act("skill:"..nativeId);act("duplicateSkill");act("editName");inp("客服副本");act("saveSkill")
eq(#S.read(),12);eq(S.read()[12].text,"只整理客户原文");yes(S.read()[12].id~=nativeId)
act("templates");st=act("template:prompt");yes(has(st.ui,"提示词工程助手"));act("saveSkill");eq(#S.read(),13)
-- Filling missing templates never overwrites the user's customized skill.
local list=S.read();local kept={};for _,s in ipairs(list)do if s.id~="calc" then kept[#kept+1]=s end end
S.save(kept);act("templates");act("fillSkills");eq(#S.read(),13)
local customText;for _,s in ipairs(S.read())do if s.id=="chat" then customText=s.text end end
eq(customText,"我自己的自由问答规则");act("fillSkills");eq(#S.read(),13)
-- Missing original selected ID falls back to a visible skill, not a dead panel.
config.skills_v1='[{"name":"唯一技能","text":"直接回答"}]';p=loadPlugin();st=p.getPanelState("问题")
yes(has(st.ui,"唯一技能"));reply("唯一答案");st=act("run");eq(st.items[1].text,"唯一答案")
-- Changed prompt resets that skill's conversation, after settings edits too.
local changed=S.read();changed[1].text="新的独立规则";S.save(changed)
reply("新答案");act("run");eq(#requests[#requests].body.messages,2)
-- Reject broken cards without overwriting any prior data or exposing native
-- editor that silently treats malformed JSON as an empty array.
for _,raw in ipairs({'{}','[{"name":"x","text":"x","mode":"invalid"}]','[{"name":"x","text":"x","memory":"false"}]','[{"id":"same","name":"x","text":"x"},{"id":"same","name":"y","text":"y"}]'}) do
  config.skills_v1=raw;eq(S.read(),nil);schema=p.getSettingsSchema();yes(schema[1].type~="entries");eq(config.skills_v1,raw)
end
config.skills_v1='[]';p=loadPlugin();p.getSettingsSchema();eq(config.skills_v1,'[]')
st=p.getPanelState("题目");yes(has(st.ui,"设置"));act("newSkill");st=act("cancelSkill");eq(config.skills_v1,'[]')
act("templates");act("template:chat");act("saveSkill");eq(#S.read(),1)
local crowded={};for i=1,24 do crowded[i]={id="s"..i,name="技能"..i,text="回答",mode="answer",memory=true}end
S.save(crowded);p=loadPlugin();p.getPanelState("x");st=act("newSkill");yes(has(st.ui,"24"));eq(#S.read(),24)
act("templates");st=act("template:chat");yes(has(st.ui,"24"));eq(#S.read(),24)
crowded[25]={name="超量",text="回答"};config.skills_v1=host.json.encode(crowded)
eq(S.read(),nil);eq(p.getSettingsSchema()[1].type,"entries","over-limit cards remain editable for repair")
table.remove(crowded,25);crowded[1].text=string.rep("x",12001);config.skills_v1=host.json.encode(crowded)
eq(S.read(),nil);eq(p.getSettingsSchema()[1].type,"entries","overlong prompt remains editable for repair")
-- Damaged encrypted config must not be seeded by schema creation.
config.skills_v1=nil;host.config.keys=function()return {"skills_v1"}end
schema=p.getSettingsSchema();yes(schema[1].type~="entries");eq(config.skills_v1,nil);host.config.keys=oldKeys
-- 0.1.3 primary action and response precede all optional skill/management UI.
config.skills_v1=nil;p=loadPlugin();st=p.getPanelState("测试问题")
local function pos(state,key,label)
  for i,n in ipairs(state.ui)do if (key and n.key==key) or (label and n.label==label) then return i end end
end
eq(pos(st,"run"),4);eq(pos(st,"skill:intent"),nil);yes(has(st.ui,"尚未生成"))
local requestCount=#requests
st=act("toggleSkills");yes(pos(st,"chooseSkill:intent")<pos(st,"run"));eq(#requests,requestCount)
st=act("skill:intent");eq(pos(st,"chooseSkill:intent"),nil);eq(st.ui[3].label,"技能：深度分析 ▾");eq(#requests,requestCount)
reply("这是生成的分析结果");st=act("run");eq(st.items[1].text,"这是生成的分析结果")
yes(pos(st,nil,"可复制回复")<pos(st,"host:settings"));yes(not has(st.ui,"尚未生成"))
st=act("toggleSkills");yes(pos(st,"chooseSkill:intent")<pos(st,nil,"可复制回复"));eq(st.items[1].text,"这是生成的分析结果")
eq(pos(st,"editSkill"),nil);eq(st.items[1].text,"这是生成的分析结果")
st=act("next");eq(#st.items,0);eq(st.ui[2].value,"")
inp("重试");replies[#replies+1]={status=401,text="secret"};st=act("run");yes(has(st.ui,"401"));eq(#st.items,0)
-- 0.1.4: choosing a skill runs once; only reply can be copied/committed.
config.skills_v1=nil;p=loadPlugin();p.getPanelState("帮我回复客户")
requestCount=#requests;reply(host.json.encode({analysis="先确认交付日期，不承诺未知库存。",reply="收到，我确认交期后回复您。"}))
st=act("chooseSkill:reply");eq(#requests,requestCount+1);eq(pos(st,"chooseSkill:reply"),nil)
eq(st.items[1].text,"收到，我确认交期后回复您。");yes(has(st.ui,"先确认交付日期"))
eq(pos(st,"newSkill"),nil);eq(pos(st,"editSkill"),nil);yes(pos(st,"host:settings")~=nil)
st=act("copyEditor");eq(st.ui[2].value,"收到，我确认交期后回复您。");yes(not st.ui[2].value:find("库存",1,true))
act("endCopy");requestCount=#requests;act("chooseSkill:does-not-exist");eq(#requests,requestCount)
inp("");act("chooseSkill:reply");eq(#requests,requestCount)
inp("0.1+0.2");st=act("chooseSkill:calc");eq(#requests,requestCount);yes(st.items[1].text:find("0.3",1,true))
local R=require("response")
eq(R.parse('plain mixed answer'),nil);eq(R.parse('{"analysis":"x","reply":""}'),nil)
eq(R.parse('{"reply":"x"}'),nil)
eq(R.parse('```json\n{"analysis":"","reply":"Only the reply"}\n```').reply,"Only the reply")
inp("重新问答");act("skill:chat")
replies[#replies+1]={status=200,text=host.json.encode({choices={{message={content="分析与回复混在一起"}}}})}
st=act("run");eq(#st.items,0);yes(has(st.ui,"格式返回"))
-- Settings mode/memory override survives adding a new native entries card.
config.skills_v1=nil;p.getSettingsSchema();config.skillMode_chat="rewrite";config.skillMemory_chat="false"
local list=host.json.decode(config.skills_v1);list[#list+1]={name="新后台技能",text="请完成任务"};config.skills_v1=host.json.encode(list)
local read=S.read();eq(read[1].mode,"rewrite");eq(read[1].memory,false)
eq(config.skillMode_chat,"rewrite");eq(config.skillMemory_chat,"false")
local foundMode,foundMemory=false,false
for _,f in ipairs(p.getSettingsSchema())do if f.key=="skillMode_chat"then foundMode=true end;if f.key=="skillMemory_chat"then foundMemory=true end end
yes(foundMode);yes(foundMemory)
reply('{"analysis":"加法结果","reply":"2"}');eq(p.testConnection(),nil)
-- Built-in host capabilities expose actions without overwriting old compatibility preferences.
host.features={toolResultActions=true};config.enhancedHost="false"
p=loadPlugin();p.getPanelState("1+1");st=act("chooseSkill:calc")
yes(pos(st,"host:result:copy:answer")~=nil)
yes(pos(st,"host:result:insert:answer")~=nil)
yes(pos(st,"host:result:replace:answer")~=nil)
eq(config.enhancedHost,"false")
for _,f in ipairs(p.getSettingsSchema()) do yes(f.key~="enhancedHost") end
host.features=nil;st=act("run");eq(pos(st,"host:result:copy:answer"),nil)
yes(pos(st,"copyEditor")~=nil)
print("PASS assertions="..total.."; LuaJ 3.0.1; deterministic calculator + HTTP fixtures + real plugin lifecycle + bundled host compatibility")
