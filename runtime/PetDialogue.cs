using System;
using System.Collections.Generic;

namespace DouDesktopPet
{
    internal static class PetDialogue
    {
        internal const string QuietIdle = "我就安静蹲在桌角，随时陪你开工。";

        private static Random Random = new Random();
        private static readonly object Sync = new object();
        private static readonly Dictionary<string[], int> Previous = new Dictionary<string[], int>();
        private static string previousLine;
        private static string previousIdle;

        private static readonly string[] EarlyMorning =
        {
            "早安，上午精神最好，先做最花脑子的事吧。",
            "新的一天开始了，喝口水或者来杯咖啡？",
            "早上好，今天也不用太赶，一步步来。",
            "早呀，先挑一件最重要的拿下~"
        };
        private static readonly string[] LateMorning =
        {
            "上午过半了，手头这段推进得怎么样？",
            "快到中午了，收完这波刚好去吃饭。",
            "顺手眨眨眼，别一直死盯着屏幕。",
            "这会儿手感不错，再往前推一点点。"
        };
        private static readonly string[] Lunch =
        {
            "到饭点了，先去吃顿热乎的吧。",
            "中午记得好好吃饭，下午才有力气忙。",
            "吃饱容易犯困，午休趴十分钟挺管用的。",
            "干饭时间到，天大地大先吃饱再说~"
        };
        private static readonly string[] Afternoon =
        {
            "下午容易犯困，站起来接杯水活动下吧。",
            "三点几啦，饮茶先啦~",
            "下午进度稳步走，离收工越来越近了。",
            "眼睛有点酸了吧，看几秒远处歇会儿。",
            "摸鱼一分钟不犯法，缓口气回来更快。"
        };
        private static readonly string[] Evening =
        {
            "傍晚了，今天这一天的进展已经很不错了。",
            "记得吃晚饭，别忙着忙着忘了时间。",
            "收尾阶段别太着急，细心点少返工。",
            "忙了一天辛苦了，晚上给自己放松下吧。"
        };
        private static readonly string[] Night =
        {
            "这么晚还在忙呀，注意护眼早点休息。",
            "夜深了，剩下的留给明天满血的你吧。",
            "屏幕亮度别开太高，做完这段就睡。",
            "都这个点了还在卷，早点收工躺平吧~"
        };
        private static readonly string[] Startup =
        {
            "我到位了，今天先忙哪件事？",
            "兜学姐就位，就在桌角陪你干活。",
            "开工吧，有需要随时派活给我。",
            "书本摊开，今天也稳步推进。",
            "坐好了，不管写代码还是改稿都陪你。",
            "新的一轮开始了，慢慢来不着急。",
            "桌角已占领，随时待命~",
            "来啦来啦，今天准备先啃哪块硬骨头？"
        };
        private static readonly string[] QuietIdlePool =
        {
            "我就安静蹲在桌角，随时陪你开工。",
            "不急，有需要直接去窗口发任务就行。",
            "桌面挺安静的，顺手喝口水吧。",
            "悄悄守在屏幕边，不打扰你专心忙。",
            "卡住了就歇两分钟，干瞪眼也没用。",
            "坐直一点，别不知不觉又低头驼背了。",
            "手头空着呢，下一件准备处理什么？",
            "歇会儿也好，灵感经常在走神时冒出来。",
            "今日小愿望：少几个报错，早点收工。",
            "在桌角晒太阳中，随时等你召唤~"
        };
        private static readonly string[] Thinking =
        {
            "收到，先理一理思路。",
            "正在分析你的问题，等我几秒。",
            "在对比几种做法，挑个顺手点的。",
            "先想清楚再动手，能省不少返工。",
            "正在梳理步骤，马上切入正题。",
            "嗯，这个有点意思，让我仔细看看。",
            "思路差不多连上了，马上开始处理。",
            "大脑高速运转中，别催别催~"
        };
        private static readonly string[] RunTool =
        {
            "正在终端跑命令，等结果回来。",
            "命令跑起来了，先等它执行完。",
            "在跑脚本和命令，我帮你盯着输出。",
            "终端正在干活，这会儿可以顺手喝口水。"
        };
        private static readonly string[] ReadTool =
        {
            "正在翻文件核对上下文，稍等一下。",
            "在读资料看细节，马上就能理清楚。",
            "正在看相关文件，别急。",
            "翻一翻现有内容，免得改漏地方。"
        };
        private static readonly string[] EditTool =
        {
            "正在修改文件，等它写完再验收。",
            "动手改内容了，一笔一划落盘中。",
            "正在调整代码和文档，稍等片刻。",
            "文件写入中，我在这儿守着进度。"
        };
        private static readonly string[] SearchTool =
        {
            "正在项目里找线索，马上定位到地方。",
            "检索相关文件中，等一下就有结果。",
            "在翻目录搜关键内容，很快好。",
            "顺藤摸瓜排查中，马上找齐。"
        };
        private static readonly string[] WebTool =
        {
            "正在查网页资料，等它带回信息。",
            "去网上翻翻参考文档，稍等一会儿。",
            "联网查资料中，看看最新说法。",
            "正在抓取页面信息，很快回来。"
        };
        private static readonly string[] AgentTool =
        {
            "开了子任务并行处理，两边一起推进。",
            "派小助手去分头查了，等它汇报。",
            "多路任务同时跑着呢，效率还不错。",
            "子任务处理中，咱们先等汇总结果。"
        };
        private static readonly string[] Working =
        {
            "正在调用工具处理，进度我帮你盯着。",
            "后台跑着呢，你先忙别的或者歇会儿。",
            "一步步推进中，目前看着挺顺的。",
            "正在动手处理，稍等一会儿出结果。",
            "工具在干活了，不差这一小会儿。",
            "稳步推进中，有动静我再叫你。",
            "手头的步骤跑起来了，坐等结果吧。",
            "正在认真干活中，别太紧张~"
        };
        private static readonly string[] Busy =
        {
            "好几个步骤一起在跑，我帮你盯着。",
            "多线并行中，进度推进得挺快。",
            "这会儿挺忙的，抱起本子加速赶进度。",
            "几个活同时在转，先别切太快。",
            "全速推进中，有结果马上告诉你。",
            "并行处理中，效率拉满咯~"
        };
        private static readonly string[] WaitingUser =
        {
            "WorkBuddy 那边需要你确认一下。",
            "卡在授权确认了，切回去点一下吧。",
            "等你拍个板，点完就继续往下跑。",
            "有个提示在等你回应，别让它久等。",
            "需要你过目确认一下，先暂停在这儿。",
            "呼唤本尊，那边等你点一下继续~"
        };
        private static readonly string[] WaitingWithTask =
        {
            "「{0}」那边需要你点一下确认。",
            "「{0}」卡在授权这一步了，去瞅一眼。",
            "「{0}」等你拍板，确认完就接着跑。",
            "「{0}」举手找你呢，快去点个同意~"
        };
        private static readonly string[] Responded =
        {
            "这轮已经处理完了，回窗口看看吧。",
            "弄好了，去验收一下结果？",
            "收工，有需要接着改的随时叫我。",
            "结果出来了，顺手给你递张小便签。",
            "这步已经落地，总体挺顺利的。",
            "搞定收工，这波配合不错~",
            "已经回复完了，记得回去看一眼。",
            "任务告一段落，先喘口气吧。"
        };
        private static readonly string[] RespondedWithTask =
        {
            "「{0}」已经弄完了，去看看结果吧。",
            "「{0}」这轮收尾了，切回窗口验收一下。",
            "「{0}」写好了，有要微调的再叫我。",
            "「{0}」搞定，结果就在那边等你。",
            "「{0}」交卷啦，看看合不合心意~",
            "「{0}」已处理完，小便签给你递过去。"
        };
        private static readonly string[] Error =
        {
            "刚才那步报错了，切回去看一眼吧。",
            "遇到点小状况，看清原因很快能修好。",
            "这步卡壳了，别慌，换个思路试试。",
            "出了点小插曲，回去看看具体提示。",
            "刚才绊了一下，等你指示下一步。"
        };
        private static readonly string[] ErrorWithTask =
        {
            "「{0}」刚才出了点报错，回去看看。",
            "「{0}」这步卡住了，一起排查一下？",
            "「{0}」遇到点小异常，去瞅瞅日志吧。"
        };
        private static readonly string[] Click =
        {
            "在呢，找我有事还是顺手戳我一下？",
            "收到，随时听候差遣。",
            "击个掌，手头的事进展顺利吗？",
            "右键可以换尺寸、切动作或开关常驻气泡。",
            "被你戳到了，要不要喝口水歇两分钟？",
            "摸摸头收到，继续陪你干活~",
            "再戳我可要收你一杯咖啡当加班费了。",
            "放心，我一直蹲在桌角看着呢。"
        };
        private static readonly string[] Drag =
        {
            "要搬家啦？找个不挡字的位置吧。",
            "拎起来咯，准备把我放哪儿？",
            "轻点拎，别把我晃晕了~",
            "换个视野也不错，带我转转。",
            "出发，挑个顺眼的角落落脚。"
        };
        private static readonly string[] Drop =
        {
            "这个位置不错，刚好不挡你视线。",
            "站稳了，我就蹲这儿陪你。",
            "新角落挺舒服，继续干活吧。",
            "落脚完成，有事随时叫我。",
            "视野一百分，就在这儿安营扎寨~"
        };
        private static readonly string[] Wake =
        {
            "我在这儿呢，一直没走丢。",
            "已经在桌面待命啦，你看我就在这儿~",
            "早就在桌角守着了，不用重复开哦。"
        };
        private static readonly string[] ListenIdle =
        {
            "听着键盘声挺连贯的，今天思路很顺？",
            "侧耳听听动静，随时准备接新任务。",
            "好像有点事要忙了？我随时待命。",
            "安静听一会儿，不打断你的节奏。",
            "支棱起耳朵等消息，一叫我就上线~"
        };
        private static readonly string[] ThinkingIdle =
        {
            "发会儿呆，顺便想想等会儿喝点什么。",
            "托腮放空几秒，给大脑腾点内存。",
            "在想刚才那个步骤，其实处理得挺干净。",
            "周几了来着……算了，先把眼前的忙完。",
            "慢下来想两秒，说不定灵感就来了~"
        };
        private static readonly string[] WaveIdle =
        {
            "嗨，抬头看我一眼，顺便放松下眼睛。",
            "招招手刷下存在感，我一直都在这儿。",
            "辛苦啦，忙完这阵记得歇一会儿。",
            "远距离击个掌，今天效率挺稳的~",
            "看这边，别把肩膀一直端得那么紧。"
        };
        private static readonly string[] StretchIdle =
        {
            "坐挺久了，跟我一起伸个懒腰吧。",
            "活动一下肩膀和脖子，别坐僵了。",
            "呼——拉伸一下，整个人松快多了。",
            "顺便转动下手腕，长时间敲字挺累的。",
            "站起来走两步也不错，我替你看着屏幕。"
        };

        internal static string NextStartup() { return NextStartup(DateTime.Now); }
        internal static string NextStartup(DateTime localNow)
        {
            lock (Sync)
                return Pick(Random.Next(100) < 50 ? TimePool(localNow) : Startup);
        }

        internal static string NextThinking() { return NextThinking(null); }
        internal static string NextThinking(string taskTitle)
        {
            return Pick(Thinking);
        }

        internal static string NextWorking() { return NextWorking(null, null); }
        internal static string NextWorking(string taskTitle, string toolName)
        {
            return String.IsNullOrWhiteSpace(toolName) ? Pick(Working) : Pick(ToolPool(toolName));
        }

        internal static string NextBusy() { return NextBusy(null, null); }
        internal static string NextBusy(string taskTitle, string toolName)
        {
            return Pick(Busy);
        }

        internal static string NextWaitingUser() { return NextWaitingUser(null); }
        internal static string NextWaitingUser(string taskTitle)
        {
            return String.IsNullOrWhiteSpace(taskTitle) ? Pick(WaitingUser) : Pick(WaitingWithTask, false, taskTitle);
        }

        internal static string NextResponded() { return NextResponded(null); }
        internal static string NextResponded(string taskTitle)
        {
            return String.IsNullOrWhiteSpace(taskTitle) ? Pick(Responded) : Pick(RespondedWithTask, false, taskTitle);
        }

        internal static string NextError() { return NextError(null); }
        internal static string NextError(string taskTitle)
        {
            return String.IsNullOrWhiteSpace(taskTitle) ? Pick(Error) : Pick(ErrorWithTask, false, taskTitle);
        }

        internal static string NextClick() { return Pick(Click); }
        internal static string NextDrag() { return Pick(Drag); }
        internal static string NextDrop() { return Pick(Drop); }
        internal static string NextWake() { return Pick(Wake); }
        internal static string NextQuietIdle() { return NextQuietIdle(DateTime.Now); }
        internal static string NextQuietIdle(DateTime localNow)
        {
            lock (Sync)
                return Pick(Random.Next(100) < 35 ? TimePool(localNow) : QuietIdlePool, true);
        }

        internal static string NextForWorkAction(string actionId, string taskTitle = null, string toolName = null)
        {
            switch (actionId)
            {
                case "03-thinking":
                    return !String.IsNullOrWhiteSpace(toolName) ? NextWorking(null, toolName) : Pick(Thinking);
                case "05-run": return Pick(Busy);
                case "04-notes":
                default: return NextWorking(null, toolName);
            }
        }

        internal static string NextIdle(string actionId, DateTime localNow)
        {
            string[] pool;
            switch (actionId)
            {
                case "06-listen": pool = ListenIdle; break;
                case "03-thinking": pool = ThinkingIdle; break;
                case "07-high-five": pool = WaveIdle; break;
                case "02-stretch": pool = StretchIdle; break;
                default: pool = QuietIdlePool; break;
            }
            lock (Sync)
                return Pick(Random.Next(100) < 40 ? TimePool(localNow) : pool, true);
        }

        internal static string[] TimePool(DateTime localNow)
        {
            int minute = localNow.Hour * 60 + localNow.Minute;
            if (minute >= 360 && minute < 600) return EarlyMorning;
            if (minute >= 600 && minute < 690) return LateMorning;
            if (minute >= 690 && minute < 840) return Lunch;
            if (minute >= 840 && minute < 1050) return Afternoon;
            if (minute >= 1050 && minute < 1260) return Evening;
            return Night;
        }

        internal static string DescribeTool(string name)
        {
            string tool = name == null ? String.Empty : name.Trim().ToLowerInvariant();
            switch (tool)
            {
                case "bash": case "powershell": case "runcommand": case "run_command":
                case "shell": case "terminal": case "cmd": return "跑命令";
                case "read": case "readfile": case "read_file": case "viewfile": case "view_file": return "翻文件";
                case "write": case "edit": case "multiedit": case "editfile": case "edit_file":
                case "writefile": case "write_file": case "notebookedit": return "改代码";
                case "glob": case "grep": case "search": case "find": case "listdir": case "list_dir":
                case "find_by_name": case "grep_search": return "找线索";
                case "websearch": case "web_search": case "webfetch": case "web_fetch": case "browser": return "搜资料";
                case "agent": case "task": case "subagent": case "invoke_subagent": return "子任务";
                case "todowrite": case "todo_write": return "理清单";
                case "skill": return "技能";
            }
            if (tool.Contains("web") || tool.Contains("browser") || tool.Contains("fetch")) return "搜资料";
            if (tool.Contains("search") || tool.Contains("grep") || tool.Contains("glob")) return "找线索";
            if (tool.Contains("read")) return "翻文件";
            if (tool.Contains("write") || tool.Contains("edit")) return "改代码";
            if (tool.Contains("bash") || tool.Contains("shell") || tool.Contains("command")) return "跑命令";
            if (tool.Contains("agent") || tool.Contains("subagent")) return "子任务";
            return "用工具";
        }

        internal static string[] ToolPool(string name)
        {
            switch (DescribeTool(name))
            {
                case "跑命令": return RunTool;
                case "翻文件": return ReadTool;
                case "改代码": return EditTool;
                case "找线索": return SearchTool;
                case "搜资料": return WebTool;
                case "子任务": return AgentTool;
                default: return Working;
            }
        }

        internal static void ResetRandomForTest(int seed)
        {
            lock (Sync)
            {
                Random = new Random(seed);
                Previous.Clear();
                previousLine = null;
                previousIdle = null;
            }
        }

        private static string Pick(string[] pool, bool idle = false, params string[] arguments)
        {
            lock (Sync)
            {
                int previous = -1;
                bool skipPrevious = pool.Length > 1 && Previous.TryGetValue(pool, out previous);
                var available = new List<int>();
                for (int i = 0; i < pool.Length; i++)
                {
                    string candidate = arguments.Length == 0 ? pool[i] : String.Format(pool[i], arguments);
                    if ((!skipPrevious || i != previous) && candidate != previousLine &&
                        (!idle || candidate != previousIdle))
                        available.Add(i);
                }
                if (available.Count == 0)
                    throw new InvalidOperationException("A dialogue pool has no distinct lines.");
                int index = available[Random.Next(available.Count)];
                string line = arguments.Length == 0 ? pool[index] : String.Format(pool[index], arguments);
                Previous[pool] = index;
                previousLine = line;
                if (idle)
                    previousIdle = line;
                return line;
            }
        }
    }
}
