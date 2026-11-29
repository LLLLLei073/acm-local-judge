import type { Directive } from 'vue';
import katex from 'katex';
import renderMathInElement from 'katex/contrib/auto-render';

const OPTIONS = {
  delimiters: [
    { left: '\\[', right: '\\]', display: true },
    { left: '\\(', right: '\\)', display: false },
    // Codeforces 页面的行内公式分隔符（历史抓取草稿仍是 $$$…$$$ 原文），需排在 $$ / $ 之前。
    { left: '$$$', right: '$$$', display: false },
    { left: '$$', right: '$$', display: true },
    { left: '$', right: '$', display: false },
  ],
  ignoredTags: ['script', 'noscript', 'style', 'textarea', 'pre', 'code', 'option'],
  throwOnError: false,
};

// v-math：在 v-html（marked+DOMPurify 之后）的 DOM 上渲染 LaTeX 公式。
// sanitized 之后才做 DOM 变换，不与 DOMPurify 冲突；重复调用幂等（已渲染内容不再含分隔符）。
export const vMath: Directive<HTMLElement> = {
  mounted(el: HTMLElement) { renderMathInElement(el, OPTIONS); },
  updated(el: HTMLElement) { renderMathInElement(el, OPTIONS); },
};
