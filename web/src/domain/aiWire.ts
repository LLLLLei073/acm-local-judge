// AI 消息的线上角色名。内部沿用了 AI SDK 的 core message 叫法（system / human），但 OpenAI 兼容
// 接口的 /chat/completions 只认 system、user、assistant：直接把 human 发出去会被严格的服务端 400，
// 导致结构化输出的降级链路整体失效。凡是走裸 fetch 的地方都必须先过这里。
export type WireRole = 'system' | 'user';

export function toWireRole(role: string): WireRole {
  return role === 'human' ? 'user' : 'system';
}

export function toWireMessages(messages: [role: string, content: string][]): { role: WireRole; content: string }[] {
  return messages.map(([role, content]) => ({ role: toWireRole(role), content }));
}
