local A={}
local function trim(s) return (tostring(s or ""):gsub("^%s+",""):gsub("%s+$","")) end
local function cfg(k,d) local v=host.config.get(k); if v==nil or trim(v)=="" then return d end return trim(v) end
function A.endpoint()
  local url=cfg("baseUrl","https://api.openai.com/v1"):gsub("/+$","")
  if not url:match("^https://[^/%s]+") or url:find("[?#%s]") or url:match("^https://[^/]*@") then
    return nil,"接口地址须为 HTTPS 地址，不含账号、查询参数或片段"
  end
  if not url:match("/chat/completions$") then url=url.."/chat/completions" end
  return url
end
function A.build(messages)
  local req={model=cfg("model",""),messages=messages,stream=false}
  if req.model=="" then return nil,"请在设置中填写模型名称" end
  local protocol=cfg("thinkingProtocol","default")
  local mode=cfg("thinkingMode","default")
  if mode~="default" then
    if protocol=="reasoning_effort" then
      req.reasoning_effort=mode=="off" and "none" or cfg("reasoningEffort","medium")
    elseif protocol=="thinking" then req.thinking={type=mode=="off" and "disabled" or "enabled"}
    elseif protocol=="enable_thinking" then req.enable_thinking=mode~="off"
    else return nil,"请先选择接口支持的思考参数格式，或将思考模式设为默认" end
  end
  local budget=cfg("maxTokens","")
  if budget~="" then
    local n=tonumber(budget)
    if not n or n%1~=0 or n<64 or n>32768 then return nil,"输出上限须为 64–32768 的整数" end
    req[cfg("tokenField","max_completion_tokens")]=n
  end
  return req
end
function A.extract(data)
  if type(data)~="table" then return nil,"响应不是 JSON 对象" end
  if data.error then return nil,"接口返回 error，请检查模型、额度和参数" end
  local c=type(data.choices)=="table" and data.choices[1]
  local m=c and c.message
  if type(m)~="table" then return nil,"响应缺少 choices[1].message" end
  if c.finish_reason=="length" then return nil,"响应达到输出上限，结果不完整；请提高上限或缩短问题" end
  if c.finish_reason=="content_filter" then return nil,"接口未提供可用答案（content_filter）" end
  local content=m.content
  if type(content)=="table" then
    local parts={}
    for _,p in ipairs(content) do if type(p)=="table" and p.type=="text" and type(p.text)=="string" then parts[#parts+1]=p.text end end
    content=table.concat(parts,"\n")
  end
  if type(content)~="string" or trim(content)=="" then
    return nil,m.reasoning_content and "接口只有思考内容，没有最终答案；请提高输出上限或检查模型" or "接口返回空答案"
  end
  -- Keep explanations, Markdown, equations, quotes and refusal text intact.
  -- Suppress only leading legacy <think> blocks, never manufacture an answer.
  content=trim(content)
  while content:sub(1,7)=="<think>" do
    local _,last=content:find("</think>",8,true)
    if not last then return nil,"思考内容未结束，没有最终答案" end
    content=trim(content:sub(last+1))
  end
  if content=="" then return nil,"接口未返回最终答案" end
  if #content>64000 then return nil,"答案超过 64 KB，请缩短问题或限制输出" end
  return content
end
function A.call(messages)
  local url,err=A.endpoint(); if not url then return nil,err end
  local req; req,err=A.build(messages); if not req then return nil,err end
  local key=cfg("apiKey","")
  if key:find("[\r\n]") then return nil,"API Key 含换行，请重新填写" end
  local headers={["Content-Type"]="application/json"}
  if key~="" then headers.Authorization="Bearer "..key end
  local timeout=tonumber(cfg("timeoutSeconds","60"))
  if not timeout or timeout<5 or timeout>120 then return nil,"超时须为 5–120 秒" end
  local ok,resp=pcall(host.http.request,"POST",url,headers,host.json.encode(req),math.floor(timeout*1000))
  -- No automatic retry: prevent duplicate charges and never log raw API/key errors.
  if not ok or not resp then return nil,"网络请求未完成，请检查联网授权、地址和连接；未自动重试" end
  if resp.status~=200 then
    local hints={[400]="请求参数或思考格式不受支持",[401]="API Key 无效",[403]="接口无权限",[404]="地址或模型不存在",[429]="限流或额度不足"}
    return nil,"HTTP "..tostring(resp.status).."："..(hints[resp.status] or "服务端异常")
  end
  local decoded,data=pcall(host.json.decode,resp.text or "")
  if not decoded then return nil,"接口返回无效 JSON" end
  return A.extract(data)
end
return A
