// Local deterministic OpenAI-compatible fixture; never forwards requests or uses real credentials.
// 兼容形态：tools(functionCalling) / response_format.json_schema / response_format.json_object / 纯文本。
// 纯文本按 prompt 关键词分发：翻译 → 中文题面；标程起草 / 修正 → 围栏 C++ 代码；其余 → ok。
import { createServer } from 'node:http';
const port=Number(process.env.ACM_AI_FIXTURE_PORT||27129);
const server=createServer(async (request,response)=>{
  response.setHeader('Access-Control-Allow-Origin',request.headers.origin||'http://127.0.0.1:27123');
  response.setHeader('Access-Control-Allow-Headers',request.headers['access-control-request-headers']||'Content-Type, Authorization');
  response.setHeader('Access-Control-Allow-Methods','GET, POST, OPTIONS');
  if(request.method==='OPTIONS'){response.writeHead(204).end();return;}
  console.log(request.method,request.url);
  response.setHeader('Content-Type','application/json; charset=utf-8');
  if(request.headers.authorization!=='Bearer fixture-key'){response.writeHead(401).end(JSON.stringify({error:{message:'Invalid fixture key'}}));return;}
  if(request.url?.endsWith('/models')){response.end(JSON.stringify({object:'list',data:[{id:'refactor-test-model',object:'model'}]}));return;}
  try {
    const chunks=[];let length=0;
    for await(const chunk of request){length+=chunk.length;if(length>2*1024*1024){response.writeHead(413).end();return;}chunks.push(chunk);}
    const body=JSON.parse(Buffer.concat(chunks).toString('utf8'));
    console.log('[mock] keys:', Object.keys(body).join(','), '| prompt:', String(body.prompt??'').slice(0,50), '| msgs:', (body.messages??[]).length, '| rf:', JSON.stringify(body.response_format??null).slice(0,120));
    const tool=body.tools?.[0]?.function;
    const jsonSchema=body.response_format?.json_schema?.schema;
    const schema=tool?.parameters??jsonSchema;
    let message={role:'assistant',content:'ok'},finish='stop';
    if(schema){
      const fields=Object.keys(schema.properties??{});
      const data=fields.includes('rating')?{rating:1200,reason:'本地固定响应：基础实现与边界处理'}:fields.includes('tests')?{tests:[{input:'1 2\n'},{input:'1000000 -1000000\n'}]}:{statement:'## 题目描述\n输入两个整数并输出它们的和。\n\n## 输入格式\n一行两个整数，绝对值不超过 1000000。\n\n## 输出格式\n输出两数之和。'};
      if(tool){message={role:'assistant',content:null,tool_calls:[{id:'fixture-call',type:'function',function:{name:tool.name,arguments:JSON.stringify(data)}}]};finish='tool_calls';}
      else message={role:'assistant',content:JSON.stringify(data)};
    }
    else {
      // 无 schema / prompt-JSON 模式：按 prompt 关键词返回确定性结果（含 JSON 模式所需的 JSON 字符串）。
      const prompt=JSON.stringify(body.messages??[]);
      let content='ok';
      if(prompt.includes('rating'))content=JSON.stringify({rating:1200,reason:'本地固定响应：基础实现与边界处理'});
      else if(prompt.includes('"tests"')||prompt.includes('tests: array'))content=JSON.stringify({tests:[{input:'1 2\n'},{input:'1000000 -1000000\n'}]});
      else if(prompt.includes('"statement"')||prompt.includes('statement: string'))content=JSON.stringify({statement:'## 题目描述\n输入两个整数并输出它们的和。\n\n## 输入格式\n一行两个整数，绝对值不超过 1000000。\n\n## 输出格式\n输出两数之和。'});
      else if(prompt.includes('hints: string'))content=JSON.stringify({hints:['先看数据范围猜复杂度，锁定「方向」。','这是前缀和 + 哈希表的典型组合（算法）。','注意负数取模与空子数组边界（坑点）。']});
      else if(prompt.includes('causes: string'))content=JSON.stringify({summary:'（本地打桩）求和溢出：未使用 long long。',causes:['求和变量用 int，最大规模下溢出','输出缺少换行'],advice:['把求和与输出改为 long long','输出以换行结尾']});
      else if(prompt.includes('markdown: string'))content=JSON.stringify({markdown:'## 思路\n（本地打桩）前缀和 + 哈希表一次扫描。\n\n## 坑点\n负数取模、空子数组。\n\n## 复杂度\n时间 O(n)，空间 O(n)。\n\n## 下次遇到怎么秒\n看到「子数组和等于 k」就上哈希表前缀和。'});
      else if(prompt.includes('翻译成简体中文'))content='## 题目描述\n\n（本地打桩）这是翻译后的中文题面，公式 $n$ 保留。\n\n## 输入格式\n\n一行两个整数。\n\n## 输出格式\n\n输出它们的和。';
      else if(prompt.includes('C++23 标准答案')||prompt.includes('修正一份'))content='```cpp\n#include <bits/stdc++.h>\nint main(){ long long a,b; std::cin>>a>>b; std::cout<<a+b<<std::endl; }\n```';
      else if(prompt.includes('交互'))content='样例交互记录（打桩）';
      message={role:'assistant',content};
    }
    response.end(JSON.stringify({id:'fixture-response',object:'chat.completion',created:1,model:'refactor-test-model',choices:[{index:0,message,finish_reason:finish}],usage:{prompt_tokens:1,completion_tokens:1,total_tokens:2}}));
  } catch {response.writeHead(400).end(JSON.stringify({error:{message:'Invalid fixture request'}}));}
});
server.listen(port,'127.0.0.1',()=>console.log(`AI fixture ready: http://127.0.0.1:${port}/v1; key: fixture-key`));
process.on('SIGINT',()=>server.close());
