// Markdown 渲染前的公式定界符规范化：把 LaTeX 的 \( \) 与 \[ \] 统一成 KaTeX 的 $ / $$ 定界符。
// 必须在 marked.parse 之前做——marked 会把 \( 当作转义吃掉，导致公式分隔符丢失无法渲染。
// 代码围栏（```…```）内的内容逐字保留。
export function normalizeMathDelimiters(text: string): string {
  const parts = text.split("```");
  for (let i = 0; i < parts.length; i += 2) {
    parts[i] = parts[i]
      .replace(/\\\[(.+?)\\\]/gs, (_m, inner: string) => "$$" + inner + "$$")
      .replace(/\\\((.+?)\\\)/gs, (_m, inner: string) => "$" + inner + "$");
  }
  return parts.join("```");
}
