import type { Problem } from '../types';
export type JudgeTool='checker'|'interactor'|'manager';
export function judgeTools(p:Pick<Problem,'mode'|'managedCommunication'|'flow'>):{required:JudgeTool[];optional:JudgeTool[];guide:string} {
  if(p.mode==='Special')return {required:['checker'],optional:[],guide:'checker input.txt output.txt answer.txt；退出码 0=AC、1=WA、2=PE，其余退出码或超限为 Judge Error。支持 testlib.h。'};
  if(p.mode==='Interactive')return {required:['interactor'],optional:['checker'],guide:'interactor input.txt transcript.txt answer.txt；通过 stdin/stdout 与选手实时问答。若使用后置 checker，交互器需写出 transcript.txt。'};
  if(p.mode==='Communication'&&p.managedCommunication)return {required:['manager'],optional:[],guide:'manager 通过 acm_manager.hpp 的 JSON Lines 协议依次启动两轮；两轮必须为新进程与新工作目录。'};
  if(p.mode==='Communication')return {required:[],optional:['checker'],guide:'引擎依次执行两轮，转发第一轮原始输出。最终输出默认按 token 精确比较，也可填写 checker。每轮分别限额，资源取最大值。'};
  if(p.mode==='Multiprocess'&&p.flow?.enabled)return {required:[],optional:[],guide:'当前使用可视化通信流程。到「成员与通信」配置顺序、消息来源与校验；已有 manager 源码保留但不执行。'};
  if(p.mode==='Multiprocess')return {required:['manager'],optional:[],guide:'manager 通过 acm_manager.hpp 调度同一程序的多个实例。argv[1] 为实例编号，argv[2] 为总数；每个实例分别限额，最终取最大值。'};
  return {required:[],optional:[],guide:'标准评测由引擎按 ASCII 空白拆分 token，逐个精确比较。无需判题源码，不做浮点容差或数值转换。'};
}
// 判题程序最小模板：可编译、协议正确，作为新手起点；切换评测类型且对应槽位为空时自动预填。
export const toolTemplates: Record<JudgeTool, string> = {
  checker: `// 最小特判模板：按 token 比较；需要浮点容差 / 多解判定时在标注处扩展（testlib.h 已内置可用）。
#include <bits/stdc++.h>
using namespace std;

int main(int argc, char** argv) {
    if (argc < 4) return 2;                       // argv: 题面输入 选手输出 标准答案
    ifstream in(argv[1]), out(argv[2]), ans(argv[3]);
    string expected, actual;
    while (ans >> expected) {
        if (!(out >> actual)) return 1;           // 选手输出缺 token -> WA
        if (actual != expected) return 1;         // TODO: 在此替换自定义判定逻辑
    }
    string extra;
    if (out >> extra) return 2;                   // 多余输出 -> PE
    return 0;                                     // 全部一致 -> AC
}
`,
  interactor: `// 最小交互器模板：argv[1]=题面输入，stdin/stdout 与选手双向管道；每条输出务必换行并 flush（endl）。
// 读到选手非法输出时回 -1 并以非 0 退出；完整协议按题面改写。
#include <bits/stdc++.h>
using namespace std;

int main(int argc, char** argv) {
    if (argc < 2) return 2;
    ifstream input(argv[1]);
    int t;
    if (!(input >> t)) return 2;
    cout << t << endl;                            // 先发给选手数据组数
    while (t--) {
        long long x;
        input >> x;
        cout << x << endl;                        // TODO: 按题面协议发送数据
        long long reply;
        if (!(cin >> reply)) return 1;            // 选手未应答
        if (reply != x * 2) { cout << -1 << endl; return 1; }  // TODO: 按题面校验应答
    }
    return 0;
}
`,
  manager: `// 最小 manager 模板（acm_manager.hpp 已内置）：init 读取输入/答案路径 -> 向各实例分发 -> 收输出判定。
// 通信题的两轮 start 协议与更多形态参考 examples/Communication.zip 与「双泊对照」示例。
#include "acm_manager.hpp"
#include <fstream>
#include <sstream>
using namespace std;

int main() {
    auto init = acm::receive();
    ifstream in(init["inputPath"].get<string>()), ans(init["answerPath"].get<string>());
    long long expected;
    ans >> expected;
    long long a, b;
    in >> a >> b;                                  // TODO: 按题面协议拆分与分发数据
    acm::send(0, to_string(a) + "\\n");
    acm::send(1, to_string(b) + "\\n");
    acm::close(0);
    acm::close(1);
    string outs[2];
    int exited = 0;
    long long sum = 0;
    while (exited < 2) {
        auto e = acm::receive();
        string type = e.value("type", "");
        if (type == "exit") exited++;
        else if (type == "output") { string s = acm::decode(e["data"]); istringstream ss(s); long long v = 0; ss >> v; sum += v; }
        else return 3;                             // 协议外事件
    }
    // TODO: 按题面校验各实例输出（示例：两实例输出之和等于期望）
    acm::verdict(sum == expected ? "AC" : "WA", sum == expected ? "" : "sum mismatch");
    return 0;
}
`,
};
export function bruteAssessment(rows:{verdict:string}[]) {
  const failed=rows.find(row=>row.verdict!=='AC');
  if(!failed)return {tone:'brute-warn',text:'该程序通过了当前全部数据。这只能说明现有数据尚未区分它；是否需要强化取决于程序本身与题目约束。'};
  if(failed.verdict==='WA'||failed.verdict==='PE')return {tone:'brute-ok',text:'已发现答案或格式差异。可据此检查候选程序的逻辑；这不能证明其复杂度不达标。'};
  if(failed.verdict==='TLE'||failed.verdict==='MLE')return {tone:'brute-warn',text:'该程序触及资源限制。请结合 CPU、墙钟和读写协议检查原因；协议等待或未 flush 也可能导致超时。'};
  return {tone:'brute-warn',text:'运行未完成：'+failed.verdict+'。先检查编译、崩溃、输出或判题工具错误，再评价数据强度。'};
}
