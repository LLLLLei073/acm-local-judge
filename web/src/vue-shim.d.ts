// 让 .ts 文件也能 import .vue 单文件组件（vue-tsc 直接解析失败时兜底；能解析到真实文件时此声明不生效）。
declare module '*.vue'
{
  import type { DefineComponent } from 'vue';
  const component: DefineComponent<Record<string, never>, Record<string, never>, unknown>;
  export default component;
}
