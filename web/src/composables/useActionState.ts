import { ref } from 'vue';

// 页面级异步操作的统一包装（管理端 App.vue 与选手端 OjPage.vue 共用）：
// - busy 按进行中的操作计数——多个操作重叠时保持 true，全部结束才落回 false；
// - 异常不向上抛，而是把 message 落进 error 供页面顶栏展示；每次操作开始时清掉上一次的 error。
export function useActionState() {
  const error = ref('');
  const busy = ref(false);
  let pendingOperations = 0;
  async function perform<T>(fn: () => Promise<T>): Promise<T | undefined> {
    error.value = '';
    pendingOperations++;
    busy.value = true;
    try { return await fn(); }
    catch (e) { error.value = e instanceof Error ? e.message : String(e); }
    finally { busy.value = --pendingOperations > 0; }
  }
  return { error, busy, perform };
}
