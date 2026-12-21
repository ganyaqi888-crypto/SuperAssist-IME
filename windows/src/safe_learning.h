#pragma once
#include <string>
#include <string_view>

// Fixed, reviewed list. Do not derive permissions from input, user files or downloaded data.
namespace superassist::recovery::learning {
// One bit of context, never the text. This protects e.g. a neutral second
// character chosen separately after a sensitive lead in the same session.
inline bool PrivateLead(std::string_view text) noexcept {
  if (text.size()<3) return false;
  constexpr std::string_view leads=u8"隐私辟谣怪癖性色情暴力杀害打伤枪刀死血虐毒赌黄裸淫奸嫖操强骚成诈骗密证码账号银卡身份证址病药";
  const auto pos=leads.find(text.substr(text.size()-3));
  return pos!=std::string_view::npos && pos%3==0;
}

inline bool SafePair(std::string_view code, std::string_view word) noexcept {
  if (code.size()!=1 || word.size()!=3) return false;
  std::string_view choices;
  switch (code[0]) {
    case 'b': choices=u8"不便别办包北半变吧帮并把本杯板步比班白百般表被边部"; break;
    case 'c': choices=u8"从出初吃场城处存层差常才春村次此程穿窗茶菜词车错长"; break;
    case 'd': choices=u8"东但到动单多大定对带底店当得懂掉段点的第等答读都队"; break;
    case 'f': choices=u8"凡分副反发复富封峰幅房放方服法福粉翻费返附非风飞饭"; break;
    case 'g': choices=u8"个光公共关刚古各告国够工感改更果根格歌给该贵跟过高"; break;
    case 'h': choices=u8"会候华合后和喝回好寒很忽惠或换横欢河活海画红花还黑"; break;
    case 'j': choices=u8"久交今件价几加及叫家将就局接教经节见觉解记近进间际"; break;
    case 'k': choices=u8"况刻口可困块客宽库康开快控款看矿科空考肯苦课跨酷靠"; break;
    case 'l': choices=u8"两乐了亮六冷另啦来林楼流理留离类绿老聊蓝路轮连里领"; break;
    case 'm': choices=u8"么买们吗呒呣嘸忙慢明木末梦每毛没满猫眉秒米美门面马"; break;
    case 'n': choices=u8"你内农南呢哪唔嗯奶宁年弄念拿暖泥牛耐能脑诺那闹难鸟"; break;
    case 'p': choices=u8"偏品坪平怕批拍拼排旁普朋泡派漂皮盆盘票篇胖苹评跑配"; break;
    case 'q': choices=u8"七且企全其前区去取圈巧曲期桥气求清确秋缺请起轻青齐"; break;
    case 'r': choices=u8"人仁仍任入如容染柔润热然燃瑞绕若荣融认让软"; break;
    case 's': choices=u8"三上书事什使十四始实少山市所收数时是水生算设试说送"; break;
    case 't': choices=u8"他停台同听图堂天太头套她它挺推提条特甜调谈跳通铁题"; break;
    case 'w': choices=u8"万为五位午味围外完屋往忘我文无晚望未温物玩碗稳维问"; break;
    case 'x': choices=u8"下习些修像先写向型学小想新星现笑系西许谢选雪需鞋项"; break;
    case 'y': choices=u8"一与也于云以元原又右因已应意月有样用眼英要越运远鱼"; break;
    case 'z': choices=u8"中主做再准只周在坐字怎总找早最正真着种自走转这重长"; break;
    default: return false;
  }
  const auto pos=choices.find(std::string_view(word));
  return pos!=std::string_view::npos && pos%3==0;
}

// Only exact, complete neutral words may go through Rime's learning selection.
// Unknown phrases, sensitive components and arbitrary names stay out by default.
inline bool SafeSelection(const std::string& input, const std::string& word) noexcept {
  if (input.size()==1) return SafePair(input,word);
  if (word.size()==3 && !input.empty())
    return SafePair(std::string_view(input).substr(0,1),word);
  static constexpr std::string_view approved[]={
    u8"一下",u8"一个",u8"一些",u8"一会",u8"一会儿",u8"一起",u8"上传",u8"上午",u8"上海",u8"上班",
    u8"下午",u8"下午好",u8"下班",u8"下载",u8"下雨",u8"下雪",u8"不好意思",u8"不客气",u8"不是",u8"不用",
    u8"不用谢",u8"不过",u8"不错",u8"世界",u8"两个",u8"中午",u8"中国",u8"中文",u8"为什么",u8"之前",
    u8"之后",u8"了解",u8"产品",u8"什么",u8"今天",u8"今年",u8"他们",u8"以后",u8"价格",u8"休息",
    u8"优化",u8"会议",u8"但是",u8"位置",u8"你们",u8"你好",u8"你好世界",u8"你好吗",u8"使用",u8"保存",
    u8"信息",u8"候选",u8"全拼",u8"公交",u8"公司",u8"公园",u8"关闭",u8"内容",u8"再见",u8"冬天",
    u8"出去",u8"出发",u8"出差",u8"分钟",u8"刚才",u8"到了",u8"制作",u8"前天",u8"办公",u8"功能",
    u8"北京",u8"午餐",u8"午饭",u8"南京",u8"去年",u8"及时",u8"反馈",u8"发给",u8"发给我",u8"只是",
    u8"可以",u8"可以的",u8"吃饭",u8"同事",u8"同学",u8"同步",u8"后天",u8"周一",u8"周三",u8"周二",
    u8"周五",u8"周六",u8"周四",u8"周日",u8"周末",u8"咖啡",u8"哪个",u8"商店",u8"喝水",u8"回去",
    u8"回家",u8"回来",u8"因为",u8"图片",u8"地铁",u8"城市",u8"处理",u8"夏天",u8"多少",u8"大学",
    u8"大家",u8"大家好",u8"天气",u8"天津",u8"奶茶",u8"好的",u8"如果",u8"学习",u8"学校",u8"学生",
    u8"安排",u8"完成",u8"对不起",u8"对方",u8"小时",u8"就是",u8"屏幕",u8"工作",u8"已经",u8"帮忙",
    u8"广州",u8"应用",u8"应该",u8"开会",u8"开发",u8"开启",u8"开始",u8"开车",u8"很好",u8"快递",
    u8"怎么",u8"怎么样",u8"总结",u8"恢复",u8"您好",u8"成都",u8"我们",u8"所以",u8"手动",u8"抱歉",
    u8"拜拜",u8"拼音",u8"收到",u8"改进",u8"放假",u8"文件",u8"文字",u8"文档",u8"方案",u8"旅游",
    u8"旅行",u8"早上",u8"早上好",u8"早安",u8"早餐",u8"早饭",u8"时候",u8"时间",u8"明天",u8"明年",
    u8"明白",u8"星期",u8"春天",u8"昨天",u8"晚上",u8"晚上好",u8"晚安",u8"晚餐",u8"晚饭",u8"晴天",
    u8"智能",u8"更新",u8"月份",u8"朋友",u8"服务",u8"杭州",u8"检查",u8"模型",u8"正常",u8"武汉",
    u8"比较",u8"水果",u8"没事",u8"没关系",u8"没有",u8"没问题",u8"注意",u8"测试",u8"消息",u8"深圳",
    u8"清楚",u8"然后",u8"版本",u8"物流",u8"现在",u8"电影",u8"电脑",u8"看一下",u8"看到",u8"看看",
    u8"看见",u8"知道",u8"确定",u8"确认",u8"秋天",u8"程序",u8"稍后",u8"稍等",u8"等等",u8"简拼",
    u8"米饭",u8"系统",u8"结束",u8"结果",u8"继续",u8"老师",u8"而且",u8"联想",u8"自动",u8"苏州",
    u8"英文",u8"苹果",u8"蔬菜",u8"西安",u8"觉得",u8"解决",u8"计划",u8"订单",u8"设置",u8"设计",
    u8"语言",u8"读书",u8"谢谢",u8"谢谢你",u8"谢谢大家",u8"质量",u8"购买",u8"资料",u8"走路",u8"跑步",
    u8"路上",u8"软件",u8"输入",u8"输入法",u8"过来",u8"运动",u8"还是",u8"这个",u8"这样",u8"这里",
    u8"进度",u8"通知",u8"那个",u8"那样",u8"那里",u8"都是",u8"重庆",u8"键盘",u8"问题",u8"需要",
    u8"非常",u8"面包",u8"音乐",u8"项目",u8"飞机",u8"饭店",u8"饮料",u8"马上",u8"高铁",u8"鼠标",
  };
  for (auto allowed:approved) if (allowed==word) return true;
  return false;
}
}  // namespace superassist::recovery::learning
