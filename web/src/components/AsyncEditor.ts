// CodeEditor 是按需加载的大块（Monaco 式编辑器，3MB+）。发版后旧页面动态 import 旧 chunk 文件名
// 会 404，组件静默白屏——这里包一层：失败自动重试，仍失败则给出「刷新页面」的错误占位。
import { defineAsyncComponent, defineComponent, h } from 'vue';

const EditorLoadError = defineComponent({
  setup() {
    return () => h('div', { class: 'editor-load-error' }, [
      h('span', '代码编辑器加载失败（可能因页面缓存了旧版本）。'),
      h('button', { class: 'text-link', onClick: () => location.reload() }, '刷新页面重试'),
    ]);
  },
});

export const CodeEditor = defineAsyncComponent({
  loader: () => import('../CodeEditor.vue'),
  errorComponent: EditorLoadError,
  delay: 150,
  timeout: 60000,
});
