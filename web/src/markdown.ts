import { marked } from 'marked';
import DOMPurify from 'dompurify';

// Markdown → 消毒后的 HTML。题面、题解、比赛简介、讨论、笔记等所有 v-html 内容都从这里出：
// marked 渲染后立刻过 DOMPurify，页面代码不再各自拼这一对调用。
// 公式定界符的规范化（\( \) / \[ \] / $$$ → $）由调用方先做 normalizeMathDelimiters（domain/mathText）；
// KaTeX 渲染发生在消毒之后，由 v-math 指令在真实 DOM 上完成（composables/mathRender）。
export function renderMarkdown(markdown: string): string {
  return DOMPurify.sanitize(marked.parse(markdown) as string);
}
