// 竞赛算法技能树：全量知识点 + 前置依赖 + 学习引导。
// 静态数据放前端；未来挂题后，掌握判定 = 该知识点挂的题（题目 tags 对齐 node.id）全部 AC。
// 引用完整性（id 唯一 / prereq 存在 / 无环）由 web/tests/skillTree.test.mjs 守护。
export interface SkillNode { id: string; name: string; intro: string; prereq: string[] }
export interface SkillGroup { id: string; name: string; icon: string; color: string; blurb: string; nodes: SkillNode[] }

export const skillGroups: SkillGroup[] = [
  {
    id: 'basics', name: '语言与基础', icon: '🧱', color: '#3c5a33',
    blurb: '一切的地基：把语言用顺、把复杂度算清、把最朴素的枚举写出花。',
    nodes: [
      { id: 'cpp-io', name: 'C++ 与输入输出', intro: '变量、循环、函数与 cin/cout、scanf/printf；竞赛里还要会开 long long、关流同步。一切代码的起点。', prereq: [] },
      { id: 'stl-basic', name: 'STL 常用容器', intro: 'vector / string / map / set / pair 的增删查改。会用 STL，代码量立减一半。', prereq: ['cpp-io'] },
      { id: 'complexity', name: '复杂度与大 O', intro: '估算算法运行次数：1 秒约 1e8~1e9 次简单运算。写代码前先算复杂度，是赛场最重要的习惯。', prereq: ['cpp-io'] },
      { id: 'enum-sim', name: '枚举与模拟', intro: '把所有可能挨个试一遍、把题意一步步照做。看起来笨，却是最不容易错的算法，多数暴力分都靠它。', prereq: ['cpp-io'] },
      { id: 'sort-binary', name: '排序与二分查找', intro: 'sort 的自定义比较器 + 在有序序列上二分定位。二分是「每次排除一半」的思想，遍布后续所有算法。', prereq: ['stl-basic', 'complexity'] },
      { id: 'prefix-diff', name: '前缀和与差分', intro: '前缀和 O(1) 求区间和，差分 O(1) 做区间加。两个互为逆运算的小技巧，是大量优化思想的源头。', prereq: ['enum-sim'] },
      { id: 'discretize', name: '离散化', intro: '值域很大但个数少时，把「值」映射成「排名」。凡是下标开不下的题都需要它。', prereq: ['sort-binary'] },
      { id: 'two-pointer', name: '双指针与尺取', intro: '两个指针同向/相向移动，把 O(n²) 的枚举压成 O(n)。求最短子段、区间配对的基础手法。', prereq: ['sort-binary'] },
      { id: 'greedy', name: '贪心', intro: '每一步都取当前最优，并会证明「局部最优 ⇒ 全局最优」。贪心难在证明，常用技巧是交换论证。', prereq: ['sort-binary'] },
      { id: 'binary-answer', name: '二分答案', intro: '答案具有单调性（「至少 x 能满足」），把求值变成判定。最小值最大化 / 最大值最小化的标配，常与贪心、DP 结合。', prereq: ['sort-binary', 'greedy'] },
      { id: 'ternary-search', name: '三分法', intro: '单峰函数上每次舍弃 1/3 区间，O(log) 求极值。凸性函数、几何调参的通用手段。', prereq: ['binary-answer'] },
    ],
  },
  {
    id: 'search', name: '搜索', icon: '🔍', color: '#3267cd',
    blurb: '把问题画成一棵树或一张图，系统地走遍所有状态。搜索是递归的实战大学校。',
    nodes: [
      { id: 'recursion', name: '递归与分治', intro: '函数调用自己：把大问题拆成同样形状的小问题。分治 = 拆开、分别解决、合并结果。', prereq: ['cpp-io'] },
      { id: 'dfs', name: 'DFS 深度优先搜索', intro: '一条路走到黑再回头。图/树的遍历、路径枚举全靠它，是后续几十个算法的骨架。', prereq: ['recursion', 'stl-basic'] },
      { id: 'bfs', name: 'BFS 广度优先搜索', intro: '一圈一圈向外扩展，第一次到达即最短。无权图最短路、状态空间搜索的标准答案。', prereq: ['dfs'] },
      { id: 'backtrack', name: '回溯与剪枝', intro: 'DFS 枚举所有方案，走到不合法就折返；剪枝则提前砍掉不可能的分支。搜索题拿分的核心手段。', prereq: ['dfs'] },
      { id: 'memo-search', name: '记忆化搜索', intro: 'DFS 算过的状态存进表里不再重算。它就是「从搜索长出来的动态规划」，是 DP 的最佳入门。', prereq: ['backtrack'] },
      { id: 'iterative-deepening', name: '迭代加深 IDDFS', intro: '限制深度逐层做 DFS，兼具 BFS 的最短性与 DFS 的省内存。答案深度未知时的选择。', prereq: ['dfs', 'bfs'] },
      { id: 'bidirectional-bfs', name: '双向 BFS', intro: '从起点和终点同时扩展，相遇即答案。搜索空间从 2^k 降到 2^(k/2)。', prereq: ['bfs'] },
      { id: 'astar', name: 'A* 搜索', intro: 'BFS 加上一个「不会高估」的估价函数，优先往看似更近的方向扩展。八数码、K 短路的经典解法。', prereq: ['bfs', 'priority-queue'] },
      { id: 'mitm', name: '折半搜索 Meet-in-the-Middle', intro: '把 n 折半分别枚举，再在中间合并。n≤40 的暴力 impossible 题，n²⁰×2 就变得可行。', prereq: ['backtrack'] },
      { id: 'dlx', name: '舞蹈链 DLX', intro: '精确覆盖问题的专用武器，把「选几行覆盖所有列」的搜索加速几个数量级。数独、棋盘覆盖的终极致法。', prereq: ['backtrack'] },
    ],
  },
  {
    id: 'dp', name: '动态规划', icon: '🎯', color: '#8556ba',
    blurb: '记住过去，避免重复：用状态与转移描述最优解。竞赛分值占比最大的板块。',
    nodes: [
      { id: 'dp-linear', name: 'DP 入门与线性 DP', intro: '状态、转移、边界、顺序四要素。从爬楼梯、最大子段和开始，学会「定义状态」这个最难的动作。', prereq: ['memo-search'] },
      { id: 'lis-lcs', name: 'LIS 与 LCS', intro: '最长上升子序列（O(n log n) 贪心+二分）与最长公共子序列。两道经典模板，考的是转移设计的功夫。', prereq: ['dp-linear', 'sort-binary'] },
      { id: 'dp-knapsack', name: '背包 DP', intro: '01 / 完全 / 多重 / 分组背包：从「选或不选」到「选几个」。容量是维度、价值是目标，倒序循环是灵魂。', prereq: ['dp-linear'] },
      { id: 'dp-interval', name: '区间 DP', intro: '以「区间长度」为阶段，枚举分割点合并左右。石子合并、能量项链、括号匹配都是它。', prereq: ['dp-linear'] },
      { id: 'dp-tree', name: '树形 DP', intro: '在树上从叶子往根做 DP。没有环、天然分层，状态常是「以 u 为根的子树」。', prereq: ['dp-linear', 'dfs'] },
      { id: 'dp-bitmask', name: '状压 DP', intro: '把集合压成二进制数当状态。n≤20 的关键词一出现就该想到它。', prereq: ['dp-linear'] },
      { id: 'plug-dp', name: '插头 DP（轮廓线）', intro: '逐格转移、维护轮廓线上的连通插头，处理棋盘上的路径/覆盖计数。状压 DP 的终极形态，n,m≤12 的骨灰级题专用。', prereq: ['dp-bitmask'] },
      { id: 'dp-digit', name: '数位 DP', intro: '逐位填数字，统计区间内满足性质的数。核心是「limit 上界限制」与记忆化。', prereq: ['dp-linear', 'memo-search'] },
      { id: 'dp-opt', name: 'DP 优化：前缀和与单调队列', intro: '把转移里重复计算的部分用前缀和、滑动窗口最小值替掉。多重背包、跳跃问题提速的关键。', prereq: ['dp-knapsack', 'monotone-queue', 'prefix-diff'] },
      { id: 'dp-slope', name: '斜率优化', intro: '把转移整理成直线方程，用单调队列维护凸壳，均摊 O(1) 转移。任务安排类问题的终极形态。', prereq: ['dp-opt'] },
      { id: 'dp-wqs', name: 'WQS 二分（带权二分）', intro: '「恰好选 k 个」的 DP 附加惩罚 λ 一起二分，把约束拆掉。 Minimum/maximum 恰好 k 段问题的通用降维打击。', prereq: ['dp-knapsack', 'binary-answer'] },
      { id: 'dp-quadrangle', name: '四边形不等式', intro: '证明代价函数满足区间包含单调，从而决策点单调，区间 DP 从 O(n³) 降到 O(n²)。', prereq: ['dp-interval'] },
      { id: 'dp-probability', name: '概率与期望 DP', intro: '期望的线性性 + 倒推或正推。设 E[x] 是「从 x 到终点的期望步数」是经典套路。', prereq: ['dp-linear'] },
      { id: 'dp-reroot', name: '换根 DP', intro: '先做一次固定根的树形 DP，再一次 DFS 把根移到邻居、O(n) 求出以每个点为根的答案。', prereq: ['dp-tree'] },
      { id: 'dp-dag', name: 'DAG 上 DP 与图上 DP', intro: '按拓扑序转移，最 长/短 路与计数一起解决。图论和 DP 的交汇点。', prereq: ['dp-linear', 'topo-sort'] },
      { id: 'dp-tree-knapsack', name: '树上背包', intro: '树形 DP 与背包的结合：子树之间做分组背包，复杂度均摊 O(n²)。选课问题的原型。', prereq: ['dp-tree', 'dp-knapsack'] },
    ],
  },
  {
    id: 'graph-basic', name: '图论基础', icon: '🕸️', color: '#17836d',
    blurb: '把关系画成点和边。遍历、排序、环与树，是所有图论算法的共同底座。',
    nodes: [
      { id: 'graph-store', name: '图的存储与遍历', intro: '邻接矩阵 / 邻接表（vector 或链式前向星），DFS/BFS 扫全图。图论一切算法的第一行代码。', prereq: ['dfs', 'bfs'] },
      { id: 'topo-sort', name: '拓扑排序', intro: 'DAG 里「先修课」顺序：每次取入度为 0 的点。判环、DAG 上 DP、依赖调度全用它。', prereq: ['graph-store'] },
      { id: 'euler-path', name: '欧拉路径与回路', intro: '一笔画：每条边恰好走一次。充要条件是连通 + 奇点个数为 0 或 2，Hierholzer 算法直接构造。', prereq: ['graph-store', 'dfs'] },
      { id: 'hamilton-path', name: '哈密顿路径', intro: '每个点恰好经过一次——NP 完全，实战用状压 DP 求解。与欧拉问题的对照能加深「点 vs 边」的理解。', prereq: ['dp-bitmask', 'graph-store'] },
      { id: 'bipartite-check', name: '二分图判定与染色', intro: '黑白染色无奇环则为二分图。图能分成两组、边只在组间——匹配问题入场券。', prereq: ['graph-store', 'dfs'] },
      { id: 'tree-dia-center', name: '树的直径与重心', intro: '直径 = 最长链（两次 DFS 或树形 DP）；重心 = 最大子树最小的点。两类「树的代表点」各有妙用。', prereq: ['graph-store', 'dp-tree'] },
      { id: 'tree-diff', name: '树上差分', intro: '点差分 / 边差分：路径修改 O(1) 标记，最后一次 DFS 汇总。配合 LCA 处理海量路径统计。', prereq: ['tree-dia-center', 'prefix-diff'] },
      { id: 'diff-constraints', name: '负环与差分约束', intro: 'SPFA 判负环；不等式组转成最短路建模。把「a-b≤c」变成图上的边是重要建模思维。', prereq: ['spfa'] },
    ],
  },
  {
    id: 'shortest-path', name: '最短路', icon: '🧭', color: '#03a89d',
    blurb: '从 A 到 B 的最小代价。不同数据范围选不同算法，是赛场最实用的工具箱。',
    nodes: [
      { id: 'floyd', name: 'Floyd 多源最短路', intro: '三重循环 O(n³) 传递闭包式松弛，代码五行。n≤500 的多源全查、图上传递闭包都用它。', prereq: ['graph-store'] },
      { id: 'dijkstra', name: 'Dijkstra 堆优化', intro: '非负权单源最短路的标准答案：优先队列取最近点再松弛，O(m log n)。', prereq: ['graph-store', 'priority-queue', 'greedy'] },
      { id: 'spfa', name: 'Bellman-Ford 与 SPFA', intro: '能处理负权的松弛迭代；SPFA 是其队列优化，还可判负环。被卡常的常客，负权时仍是首选。', prereq: ['graph-store'] },
      { id: 'layered-graph', name: '分层图最短路', intro: '把「免费次数/状态」复制成多层图再跑最短路。分层是图论最常用的建模技巧之一。', prereq: ['dijkstra'] },
      { id: 'k-shortest', name: '次短路与 K 短路', intro: '同时维护最短与次短，或 A* + 可持久化堆。K 短路是搜索与最短路的综合应用。', prereq: ['dijkstra', 'astar'] },
    ],
  },
  {
    id: 'spanning-lca', name: '生成树与 LCA', icon: '🌳', color: '#b76219',
    blurb: '树是最温柔的图：n 个点 n-1 条边、无环。生成树与最近公共祖先是树上问题的两根支柱。',
    nodes: [
      { id: 'mst-kruskal', name: '最小生成树 Kruskal', intro: '边从小到大选，不连通就并入，并查集判环。MST 的默认写法，还引出「瓶颈路」思想。', prereq: ['dsu', 'sort-binary', 'graph-store'] },
      { id: 'mst-prim', name: 'Prim', intro: '点驱动：每次把离树最近的点拉进来。稠密图 O(n²) 比 Kruskal 更稳。', prereq: ['graph-store', 'priority-queue'] },
      { id: 'second-mst', name: '次小生成树', intro: '严格/非严格次小：先求 MST，再枚举非树边替换环上最大（或次大）边。', prereq: ['mst-kruskal', 'lca-doubling'] },
      { id: 'mdst', name: '最小树形图', intro: '有向图上的最小生成树（每个点选一条入边），朱刘算法。竞赛冷门但建模思想独特。', prereq: ['mst-kruskal'] },
      { id: 'lca-doubling', name: 'LCA 倍增', intro: '预处理 2^j 级祖先，两个指针跳到最近公共祖先。树上路径问题的基础设施。', prereq: ['dfs', 'binary-lifting', 'graph-store'] },
      { id: 'lca-hld', name: 'LCA 树剖 / 欧拉序', intro: '重链剖分把路径切成 O(log n) 段接线段树；欧拉序 + ST 表 O(1) 查询。两种进阶 LCA。', prereq: ['lca-doubling', 'segment-tree'] },
      { id: 'dsu-on-tree', name: '树上启发式合并', intro: '轻儿子重算、重儿子保留，均摊 O(n log n) 统计子树信息。「离线查子树」的万能技巧。', prereq: ['dp-tree'] },
      { id: 'virtual-tree', name: '虚树', intro: '只保留关键点与其 LCA、把树压到 O(k) 规模再 DP。k 次询问「树上关键点问题」的标配优化。', prereq: ['lca-doubling', 'dp-tree'] },
    ],
  },
  {
    id: 'connectivity', name: '连通性与 SCC', icon: '🔗', color: '#aa00aa',
    blurb: 'Tarjan 一把梭：把有向图缩成 DAG，把无向图的关节找出来。图论进阶的门票。',
    nodes: [
      { id: 'scc-tarjan', name: '强连通分量 Tarjan', intro: '一个栈 + dfn/low，一遍 DFS 找出所有互相可达的点对。有向图结构分析的第一课。', prereq: ['dfs', 'graph-store'] },
      { id: 'scc-condense', name: '缩点与 DAG 建模', intro: '把每个 SCC 缩成一个点，有向图变 DAG，随即可以拓扑排序 + DP。半连通、路径统计都靠它。', prereq: ['scc-tarjan', 'topo-sort'] },
      { id: 'cut-vertex', name: '割点与桥', intro: '删掉后图断裂的点/边：dfn 与 low 的无向图版本。网络可靠性的经典模型。', prereq: ['dfs', 'graph-store'] },
      { id: 'v-dcc', name: '双连通分量', intro: '点双 / 边双：内部无割点的「坚固岛」。缩点后成树，圆方树是进阶工具。', prereq: ['cut-vertex'] },
      { id: 'sat-2', name: '2-SAT', intro: '一堆「要么…要么…」约束能否全部满足：变量拆点建图，SCC 判可行性并构造方案。', prereq: ['scc-tarjan', 'scc-condense'] },
    ],
  },
  {
    id: 'flow', name: '网络流', icon: '🌊', color: '#3267cd',
    blurb: '把「容量约束下的最大输送」建成流网络。模型难建，代码固定，分数昂贵。',
    nodes: [
      { id: 'flow-concept', name: '网络流概念与反向边', intro: '源汇、容量、增广路与反向边的意义。理解「为什么反向边合法」是流算法唯一的难点。', prereq: ['bfs', 'graph-store'] },
      { id: 'ek', name: 'Edmonds-Karp', intro: 'BFS 找最短增广路直到无路可增，O(nm²)。代码最短的流算法，理解流过程首选。', prereq: ['flow-concept'] },
      { id: 'dinic', name: 'Dinic', intro: 'BFS 分层 + DFS 多路增广，O(n²m)。实战网络流的标准实现，配合当前弧优化。', prereq: ['ek'] },
      { id: 'min-cut', name: '最小割及其应用', intro: '最大流 = 最小割（max-flow min-cut）。「最少删除多少使图断开」类问题的统一归宿。', prereq: ['dinic'] },
      { id: 'mcmf', name: '费用流', intro: '每次走费用最短的增广路（SPFA/Dijkstra 驱动）。供需匹配、带代价调度都建成费用流。', prereq: ['dinic', 'spfa'] },
      { id: 'hungarian', name: '二分图匹配匈牙利', intro: '增广路找对象：有冲突就腾位置。二分图最大匹配的教科书算法，代码 20 行。', prereq: ['bipartite-check', 'dfs'] },
      { id: 'km', name: '带权匹配 KM', intro: '顶标 + 相等子图求完备完美匹配。二分图带权最大匹配的专用算法（也可费用流替代）。', prereq: ['hungarian'] },
    ],
  },
  {
    id: 'ds', name: '数据结构', icon: '🏛️', color: '#bb4878',
    blurb: '让「修改 + 查询」都跑进对数级。竞赛里最庞大、也最能体现功力的板块。',
    nodes: [
      { id: 'stack-monotone', name: '栈与单调栈', intro: '维护「栈内保持单调」：下一个更大元素、直方图最大矩形 O(n) 解决。', prereq: ['stl-basic'] },
      { id: 'monotone-queue', name: '单调队列', intro: '队头滑动窗口最值，队尾保持单调。滑动窗口、DP 优化的常客。', prereq: ['two-pointer'] },
      { id: 'priority-queue', name: '堆与优先队列', intro: 'priority_queue：插入/取最值 O(log n)。堆优化 Dijkstra、合并果子、中位数都对它。', prereq: ['stl-basic'] },
      { id: 'dsu', name: '并查集', intro: '路径压缩 + 按秩合并，近似 O(1) 合并集合。连通性问题的万能胶水。', prereq: ['enum-sim'] },
      { id: 'dsu-weighted', name: '带权 / 种类并查集', intro: '在并查集上维护「到根的权值/相对关系」。食物链、关押罪犯是经典模型。', prereq: ['dsu'] },
      { id: 'sparse-table', name: 'ST 表', intro: '倍增预处理区间最值，O(1) 查询但不可修改。静态 RMQ 的最快解。', prereq: ['binary-lifting'] },
      { id: 'fenwick', name: '树状数组', intro: 'lowbit 魔法：单点改 + 前缀查 O(log n)。比线段树短十倍，能解决的事先想它。', prereq: ['prefix-diff'] },
      { id: 'fenwick-adv', name: '树状数组进阶', intro: '差分技巧实现区间改区间查，配合离散化做逆序对、二维偏序。', prereq: ['fenwick', 'discretize'] },
      { id: 'segment-tree', name: '线段树', intro: '递归分治的区间结构：单点/区间修改与查询 O(log n)。数据结构的半壁江山。', prereq: ['recursion', 'fenwick'] },
      { id: 'segment-tree-adv', name: '线段树进阶', intro: '懒标记区间赋值、动态开点、线段树合并与分裂。权值线段树是很多高级算法的零件。', prereq: ['segment-tree'] },
      { id: 'bst-treap', name: '平衡树 Treap / Splay', intro: '旋转/分裂合并让 BST 保持随机平衡，支持插入删除排名前驱后继。洛谷 P3369 是试金石。', prereq: ['segment-tree'] },
      { id: 'hld', name: '树链剖分', intro: '把树剖成重链，路径操作变线段树区间操作。树上「路径加 / 路径查」的标配。', prereq: ['lca-doubling', 'segment-tree'] },
      { id: 'mo-algorithm', name: '分块与莫队', intro: '优雅的暴力：按块排序询问，指针移动均摊 O(n√n)。无修改区间统计的杀手锏。', prereq: ['sort-binary'] },
      { id: 'persistent', name: '可持久化与主席树', intro: '每个版本保留一条修改路径（动态开点），历史版本可查。区间第 k 小的标准解。', prereq: ['segment-tree-adv'] },
      { id: 'trie', name: '字典树 Trie', intro: '按字符逐层建树，前缀检索 O(|s|)。AC 自动机、异或 Trie 的地基。', prereq: ['stl-basic'] },
      { id: 'trie-xor', name: '01-Trie 与异或极值', intro: '把数字按位插进二叉 Trie，贪心走异或最大的分支。异或最值问题的专用结构。', prereq: ['trie'] },
      { id: 'cdq', name: 'CDQ 分治', intro: '「左半对右半的贡献」分治处理，把修改-查询的偏序问题降一维。三维偏序的标配。', prereq: ['recursion', 'fenwick-adv'] },
      { id: 'binary-search-offline', name: '整体二分', intro: '所有询问一起二分答案，分治时分配操作到两侧。离线第 k 小的通法。', prereq: ['cdq'] },
      { id: 'li-chao', name: '李超线段树', intro: '维护「区间直线取最大」，插入查询 O(log n)。斜率优化的在线替代品。', prereq: ['segment-tree', 'dp-slope'] },
      { id: 'seg-tree-divide', name: '线段树分治', intro: '「操作只存活于一个时间区间」时把操作挂到线段树节点上 DFS，配合可撤销并查集等。时间维分治的标准姿势。', prereq: ['segment-tree-adv', 'offline'] },
    ],
  },
  {
    id: 'string', name: '字符串', icon: '🔤', color: '#d97a1a',
    blurb: '模式匹配与子串结构。从哈希到后缀自动机，一条越走越深的隧道。',
    nodes: [
      { id: 'string-hash', name: '字符串哈希', intro: '把串看成 b 进制大数取模，O(1) 比较任意子串。最快写出子串比较的方式（注意卡哈希）。', prereq: ['prefix-diff'] },
      { id: 'kmp', name: 'KMP 与前缀函数', intro: 'next 数组记录「最长相等前后缀」，失配不回头。单模式匹配 O(n+m) 的基石。', prereq: ['two-pointer'] },
      { id: 'z-function', name: 'Z 函数（扩展 KMP）', intro: 'z[i] = 后缀 i 与整串的最长公共前缀。与 KMP 互为表里，很多子串题直接用。', prereq: ['kmp'] },
      { id: 'manacher', name: 'Manacher', intro: '插入分隔符 + 利用回文镜像，O(n) 求全部回文半径。回文问题的唯一线性解。', prereq: ['two-pointer'] },
      { id: 'ac-automaton', name: 'AC 自动机', intro: 'Trie 上的 KMP：fail 指针失配跳转，多模式串同时匹配。敏感词、病毒特征码的标配。', prereq: ['kmp', 'trie'] },
      { id: 'suffix-array', name: '后缀数组 SA', intro: '所有后缀排序（倍增或 DC3），配合 height 数组的 LCP。子串问题的通用重武器。', prereq: ['kmp', 'sort-binary'] },
      { id: 'sam', name: '后缀自动机 SAM', intro: '一个自动机装下所有子串：每个状态是一类 endpos 相同的子串。字符串终极数据结构。', prereq: ['ac-automaton'] },
      { id: 'general-sam', name: '广义 SAM', intro: '把多个串建进同一个 SAM，处理多串子串问题（公共子串、子串去重计数）。', prereq: ['sam'] },
      { id: 'suffix-tree', name: '后缀树与后缀树上问题', intro: 'SAM 的 parent 树即反序后缀树。树上 DSU/DP 统计子串答案是进阶玩法。', prereq: ['sam'] },
      { id: 'lyndon', name: '最小表示法', intro: '循环同构串的最小表示（Lyndon/Duval 算法），O(n) 判断两个环串是否相同。', prereq: ['kmp'] },
    ],
  },
  {
    id: 'math', name: '数学', icon: '📐', color: '#aa00aa',
    blurb: '数论、组合、几何与博弈。定理多、证明长，但模板一旦写熟，题就是送分。',
    nodes: [
      { id: 'bitwise', name: '位运算技巧', intro: '与或非异或、lowbit、枚举子集。状压 DP、线性基、01-Trie 的语言基础。', prereq: ['cpp-io'] },
      { id: 'qpow', name: '快速幂', intro: '二分指数：a^k O(log k) 求出。取模乘法世界的乘法器，几乎所有数论算法的零件。', prereq: ['bitwise'] },
      { id: 'gcd', name: 'GCD 与扩展欧几里得', intro: '辗转相除求最大公约数；扩展版顺手解出 ax+by=gcd 的系数——解线性同余方程的钥匙。', prereq: ['recursion'] },
      { id: 'prime-sieve', name: '素数判定与埃氏筛', intro: '试除判素 + 埃拉托斯特尼筛 O(n log log n)。数值范围 ≤1e7 时的素数表来源。', prereq: ['enum-sim'] },
      { id: 'linear-sieve', name: '线性筛与最小质因子', intro: '每个合数只被最小质因子筛一次，O(n)。顺带求欧拉函数、约数个数等积性函数。', prereq: ['prime-sieve'] },
      { id: 'factorize', name: '算术基本定理与因数分解', intro: '试除/Pollard-Rho 分解质因数，约数个数与约数和公式。数论题的第一步常是分解。', prereq: ['linear-sieve'] },
      { id: 'mod-inverse', name: '同余与逆元', intro: '除法取模要靠逆元：费马小定理 / 扩展欧几里得 / 线性递推批量求。组合数的分母靠它活着。', prereq: ['gcd', 'qpow'] },
      { id: 'euler-phi', name: '欧拉函数与欧拉定理', intro: 'φ(n) 数互质的个数；a^φ(n)≡1 (mod n)。欧拉降幂处理超大指数取模。', prereq: ['linear-sieve', 'mod-inverse'] },
      { id: 'fermat', name: '费马小定理', intro: 'p 为质数时 a^(p-1)≡1。逆元、素性检测（Miller-Rabin）的理论根基。', prereq: ['mod-inverse'] },
      { id: 'matrix-qpow', name: '矩阵与矩阵快速幂', intro: '把递推式写成矩阵乘法，快速幂加速到 O(k³ log n)。斐波那契十万项、图上走 k 步的解法。', prereq: ['qpow'] },
      { id: 'crt', name: '中国剩余定理 CRT/EXCRT', intro: '合并同余方程组；扩展版处理不互质模数。答案是「逐个合并」的构造思想。', prereq: ['gcd', 'mod-inverse'] },
      { id: 'lucas', name: '卢卡斯定理', intro: 'C(n,m) mod p（p 较小）拆成各位组合数相乘。大组合数取模的专用通道。', prereq: ['mod-inverse'] },
      { id: 'combinatorics', name: '组合数学基础', intro: '加法/乘法原理、杨辉三角、隔板法。所有「方案数」问题的语言。', prereq: ['mod-inverse'] },
      { id: 'inclusion-exclusion', name: '容斥原理', intro: '「至少」变「恰好」的转换器：2^n 子集符号交替。从朴素容斥到子集卷积一路延伸。', prereq: ['combinatorics', 'dp-bitmask'] },
      { id: 'catalan', name: '卡特兰 / 斯特林数', intro: '卡特兰数（合法括号/出栈序）、斯特林数（拆分分组）。识模型即得答案的著名数列。', prereq: ['combinatorics'] },
      { id: 'ntt', name: '多项式入门 NTT', intro: 'FFT 的模数版：卷积加速大数乘法与生成函数计算。多项式家族的入口，进阶必备。', prereq: ['matrix-qpow', 'combinatorics'] },
      { id: 'gf', name: '生成函数初步', intro: '把数列装进多项式：普通/指数生成函数把递推变乘法。配合 NTT 卷积可 O(n log n) 求前 n 项。', prereq: ['ntt'] },
      { id: 'gauss', name: '高斯消元', intro: 'O(n³) 解线性方程组，异或方程组同理（开关问题）。自由元与无解判定的细节要背熟。', prereq: ['matrix-qpow'] },
      { id: 'linear-basis', name: '线性基', intro: '把一组数压成 O(log V) 的线性无关组，O(log²) 查最大异或、判可达异或值。异或空间的「向量空间」。', prereq: ['bitwise', 'gauss'] },
      { id: 'mobius', name: '莫比乌斯反演', intro: 'μ 函数 + Dirichlet 卷积，把「gcd 恰好为 d」转成「gcd 为 d 的倍数」。数论统计题的顶点。', prereq: ['linear-sieve', 'divisor-block'] },
      { id: 'divisor-block', name: '数论分块（整除分块）', intro: '⌊n/i⌋ 只有 O(√n) 种取值，同值段一起算。所有含整除求和的式子都靠它降到根号。', prereq: ['two-pointer'] },
      { id: 'du-sieve', name: '杜教筛', intro: '用 S(n)=前缀和递归式在 O(n^(2/3)) 求积性函数前缀和。μ、φ 前缀和的进阶筛法。', prereq: ['mobius'] },
      { id: 'game-theory', name: '博弈论 Nim 与 SG 函数', intro: '异或和判必胜；SG 定理把任意博弈转成 Nim。打表找规律是实战第一手段。', prereq: ['bitwise'] },
      { id: 'geometry-basic', name: '计算几何基础', intro: '叉积判左右、点积夹角、线段相交跨立试验。所有几何题的原子操作。', prereq: ['stl-basic'] },
      { id: 'convex-hull', name: '凸包与旋转卡壳', intro: 'Andrew 排序+扫描求凸包；旋转卡壳 O(n) 求最远点对。平面点集的骨架结构。', prereq: ['geometry-basic', 'sort-binary'] },
      { id: 'half-plane', name: '半平面交', intro: '求所有半平面交集（即凸核），双端队列扫描 O(n log n)。可行性区域、视野问题的核心。', prereq: ['convex-hull'] },
    ],
  },
  {
    id: 'misc', name: '杂项技巧', icon: '🧰', color: '#808080',
    blurb: '不成体系但无处不在的通用思想。掌握它们，很多题会从「不可能」变成「显然」。',
    nodes: [
      { id: 'binary-lifting', name: '倍增', intro: '预处理 2^j 步的信息，任意 k 步拆成二进制跳。LCA、ST 表、快速幂共同的思想内核。', prereq: ['sort-binary'] },
      { id: 'offline', name: '离线处理', intro: '把询问全读进来按方便的顺序处理再输出。离线往往能做在线做不到的复杂度。', prereq: ['stl-basic'] },
      { id: 'randomized', name: '随机化与模拟退火', intro: '随机打乱/随机选值 + 概率证明；模拟退火用温度控制「接受更差解」。数据随机题、NP 难题的实用骗分。', prereq: ['greedy'] },
      { id: 'constructive', name: '构造题思想', intro: '题目要求「输出一组方案」：从简单构造出发找不变量（奇偶、和差、交换不变）。构造题三连问：存在？规模？验证？', prereq: ['greedy', 'enum-sim'] },
      { id: 'bitset', name: '位集 bitset', intro: '一个 bit 一份信息，位运算并行把 O(n²) 压成 O(n²/64)。可达性、布尔卷积的提速神器。', prereq: ['bitwise', 'stl-basic'] },
      { id: 'io-opt', name: '卡常与 IO 优化', intro: '快读快写、O2、循环展开、减少取模。最后 10% 的时限，往往由这些细节决定。', prereq: ['cpp-io', 'complexity'] },
    ],
  },
];

// 全部节点扁平索引（id → 节点），供跳转与学习路径计算。
export const skillNodes: Map<string, SkillNode & { groupId: string }> = new Map(
  skillGroups.flatMap(g => g.nodes.map(n => [n.id, { ...n, groupId: g.id }] as const)),
);

// 从某知识点回溯完整学习路径：递归展开全部前置，去重后按依赖顺序输出（被依赖者在前）。
export function learningPath(id: string): string[] {
  const seen = new Set<string>();
  const order: string[] = [];
  const visit = (nid: string) => {
    if (seen.has(nid)) return;
    seen.add(nid);
    const node = skillNodes.get(nid);
    for (const pre of node?.prereq ?? []) visit(pre);
    order.push(nid);
  };
  visit(id);
  return order;
}

// 预留：掌握状态（本轮无题目，恒为空）。未来实现：题目 tags 对齐 node.id，
// 该知识点挂的全部题目 AC（training.solvedProblemIds）即视为已掌握；前置未掌握则知识点「未解锁」。
export const emptyMastery = (): Set<string> => new Set();
export const isLocked = (node: SkillNode, mastery: Set<string>) => node.prereq.some(p => !mastery.has(p));

// —— 题目挂载与掌握判定 ——
// 批量出题管线（tools/skill-problems）把「知识点名」写进题目 tags（去空白、≤16 字符），
// 这里按同一规则把题库对齐到知识点：任一题目 AC 即视为掌握该知识点（卡片展示 通过/总题数）。
export interface NodeStat { total: number; solved: number; problemIds: string[] }
export const nodeTag = (name: string) => name.replace(/\s+/g, '').slice(0, 16);
const tagIndex: Map<string, string> = new Map(
  [...skillNodes.values()].map(n => [nodeTag(n.name), n.id] as const),
);
// 题库标签 → 知识点（找不到返回 undefined：普通标签不参与联动）。
export function skillNodeByTag(tag: string): SkillNode | undefined {
  const id = tagIndex.get(nodeTag(tag));
  return id ? skillNodes.get(id) : undefined;
}
export function nodeStats(problems: { id: string; tags?: string[] }[], solvedIds: readonly string[]): Map<string, NodeStat> {
  const solved = new Set(solvedIds);
  const stats = new Map<string, NodeStat>();
  for (const node of skillNodes.values()) stats.set(node.id, { total: 0, solved: 0, problemIds: [] });
  for (const p of problems) for (const t of p.tags ?? []) {
    const id = tagIndex.get(nodeTag(t));
    const stat = id ? stats.get(id) : undefined;
    if (!stat) continue;
    stat.total++; stat.problemIds.push(p.id);
    if (solved.has(p.id)) stat.solved++;
  }
  return stats;
}
