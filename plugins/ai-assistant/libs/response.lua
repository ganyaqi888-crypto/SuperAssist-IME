local R={}
R.instruction=[=[输出格式（适用于所有技能，包括改写和翻译）：只返回一个 JSON 对象，包含两个字符串字段 {"analysis":"简短分析","reply":"可直接复制的正文"}，不要用代码围栏包裹。
analysis 是面向用户的结论、依据、语气建议或必要假设，最多300字；不是内部思维过程，不输出隐含推理链。
reply 只放最终答复、译文、改写成稿或可发给对方的消息，不带“回复如下”等前缀，不夹带对用户的分析说明。
对问答技能，reply 放可独立阅读的答案；对沟通技能，reply 放用户可直接发给对方的措辞。
对深度分析或意图分析技能：输入是对话时，analysis 分析意图，reply 给出站在用户立场可直接发给对方的建议回复；输入是普通分析问题时，reply 给出结论。缺少关系或立场时在 analysis 说明假设，回复采用稳妥中性语气，不擅自承诺。
用户要求只给正文时仍使用这个结构，analysis 可以是空字符串。所有正文内换行和引号按 JSON 转义。]=]
function R.parse(raw)
  if type(raw)~="string" then return nil,"模型返回格式无效" end
  local text=raw:gsub("^%s*```json%s*",""):gsub("^%s*```%s*",""):gsub("%s*```%s*$","")
  local ok,data=pcall(host.json.decode,text)
  if not ok or type(data)~="table" or type(data.analysis)~="string" or type(data.reply)~="string"
    or not data.reply:find("%S") then
    return nil,"模型没有按「分析＋回复」格式返回，请点重新生成；未把混合内容当作可复制回复。"
  end
  if #data.analysis>6000 or #data.reply>60000 then return nil,"分析或回复过长，请缩短要求后重试" end
  return {analysis=data.analysis,reply=data.reply}
end
return R
