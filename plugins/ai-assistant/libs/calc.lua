-- Deterministic bounded rational parser. No load/eval/Java/OS calls.
-- Exact decimal arithmetic within conservative integer bounds. Transcendentals
-- are explicitly approximate; values exceeding bounds fail rather than round silently.
local C = {}
local LIMIT = 1000000000000
local function fail(s) error(s, 0) end
local function checked(x)
  if x ~= x or x == math.huge or x == -math.huge then fail("结果非有限数") end
  if math.abs(x) > LIMIT then fail("超出本地安全精度范围（中间整数最多 10^12）") end
  return x
end
local function gcd(a,b)
  a,b = math.abs(a),math.abs(b)
  while b ~= 0 do a,b = b,a%b end
  return a
end
local function rational(n,d)
  if d == 0 then fail("除数不能为零") end
  checked(n); checked(d)
  if d < 0 then n,d=-n,-d end
  local g = gcd(n,d)
  return {n=n/g,d=d/g}
end
local function value(a) return a.x or a.n/a.d end
local function approx(x) return {x=checked(x)} end
local function neg(a) return a.x and approx(-a.x) or rational(-a.n,a.d) end
local function add(a,b)
  if a.x or b.x then return approx(value(a)+value(b)) end
  local g=gcd(a.d,b.d)
  return rational(checked(a.n*(b.d/g))+checked(b.n*(a.d/g)),checked(a.d*(b.d/g)))
end
local function mul(a,b)
  if a.x or b.x then return approx(value(a)*value(b)) end
  local g,h=gcd(a.n,b.d),gcd(b.n,a.d)
  return rational(checked((a.n/g)*(b.n/h)),checked((a.d/h)*(b.d/g)))
end
local function div(a,b)
  if value(b)==0 then fail("除数不能为零") end
  if a.x or b.x then return approx(value(a)/value(b)) end
  return mul(a,rational(b.d,b.n))
end
local function power(a,b)
  local p=value(b)
  if math.abs(p)>100 then fail("指数绝对值不能超过 100") end
  if not a.x and not b.x and b.d==1 then
    if p < 0 then a=div(rational(1,1),a); p=-p end
    local out=rational(1,1)
    while p>0 do
      if p%2==1 then out=mul(out,a) end
      p=math.floor(p/2)
      if p>0 then a=mul(a,a) end
    end
    return out
  end
  return approx(value(a)^p)
end
local funcs={sqrt=math.sqrt,abs=math.abs,sin=math.sin,cos=math.cos,tan=math.tan,
  log=math.log,exp=math.exp,floor=math.floor,ceil=math.ceil}
local function parse(s)
  if #s>512 then fail("表达式最多 512 字节") end
  s=s:gsub("×","*"):gsub("÷","/"):gsub("−","-"):gsub("（","("):gsub("）",")"):gsub("％","%%")
  local tokens,i={},1
  while i<=#s do
    local ch=s:sub(i,i)
    if ch:match("%s") then i=i+1
    else
      local tail=s:sub(i)
      local t=tail:match("^%d+%.?%d*") or tail:match("^%.%d+") or tail:match("^[a-zA-Z]+")
      if not t then
        if not ch:match("[+%-%*/%^%%%(%) ]") then fail("不支持的字符："..ch) end
        t=ch
      end
      tokens[#tokens+1]=t; i=i+#t
      if #tokens>192 then fail("表达式过长") end
    end
  end
  local pos,depth=1,0
  local expression,unary,pow,primary
  local function take(t) if tokens[pos]==t then pos=pos+1; return true end return false end
  local function enter() depth=depth+1; if depth>32 then fail("表达式嵌套过深") end end
  primary=function()
    enter()
    local t=tokens[pos]; pos=pos+1
    local a
    if not t then fail("表达式不完整")
    elseif t=="(" then a=expression(); if not take(")") then fail("缺少右括号") end
    elseif t:match("^%d") or t:match("^%.") then
      local int,dec=t:match("^(%d*)%.(%d*)$")
      if int then
        if #dec>10 then fail("小数位数最多 10 位") end
        a=rational(tonumber((int=="" and "0" or int)..dec),10^#dec)
      else a=rational(tonumber(t),1) end
    elseif t=="pi" then a=approx(math.pi)
    elseif t=="e" then a=approx(math.exp(1))
    elseif funcs[t] then
      if not take("(") then fail("函数需要括号") end
      a=expression(); if not take(")") then fail("缺少右括号") end
      if t=="abs" and not a.x then a=rational(math.abs(a.n),a.d)
      elseif t=="floor" or t=="ceil" then a=rational(funcs[t](value(a)),1)
      elseif t=="sqrt" and not a.x and a.n>=0 and math.sqrt(a.n)%1==0 and math.sqrt(a.d)%1==0 then a=rational(math.sqrt(a.n),math.sqrt(a.d))
      else a=approx(funcs[t](value(a))) end
    else fail("不支持的标识符："..t) end
    while take("%") do a=div(a,rational(100,1)) end
    depth=depth-1
    return a
  end
  pow=function() local a=primary(); if take("^") then a=power(a,unary()) end; return a end
  unary=function()
    enter()
    local a
    if take("+") then a=unary() elseif take("-") then a=neg(unary()) else a=pow() end
    depth=depth-1; return a
  end
  local function term()
    local a=unary()
    while true do if take("*") then a=mul(a,unary()) elseif take("/") then a=div(a,unary()) else return a end end
  end
  expression=function()
    local a=term()
    while true do if take("+") then a=add(a,term()) elseif take("-") then a=add(a,neg(term())) else return a end end
  end
  local a=expression()
  if pos<=#tokens then fail("多余内容或缺少运算符："..tokens[pos]) end
  return a
end
-- LuaJ 3.0.1 string.format("%d") truncates to 32 bits and %.0f does not
-- implement C precision. Format bounded integers ourselves, digit by digit.
local function integer(n)
  if n==0 then return "0" end
  local sign=n<0 and "-" or ""; n=math.abs(n); local out=""
  while n>0 do local digit=n%10; out=string.char(48+digit)..out; n=math.floor(n/10) end
  return sign..out
end
local function format(a)
  if a.x then return string.format("%.12g",a.x),false end
  if a.d==1 then return integer(a.n),true end
  local d=a.d
  while d%2==0 do d=d/2 end
  while d%5==0 do d=d/5 end
  if d~=1 then return integer(a.n).."/"..integer(a.d).."（约 "..tostring(a.n/a.d).."）",true end
  local sign=a.n<0 and "-" or ""
  local n=math.abs(a.n); local whole=math.floor(n/a.d); local rem=n%a.d; local digits={}
  while rem~=0 and #digits<40 do
    rem=rem*10; digits[#digits+1]=tostring(math.floor(rem/a.d)); rem=rem%a.d
  end
  return sign..integer(whole).."."..table.concat(digits),true
end
function C.evaluate(s)
  local ok,a=pcall(parse,s or "")
  if not ok then return nil,tostring(a) end
  local out,exact=format(a)
  return {text=out,exact=exact,value=value(a)},nil
end
return C
