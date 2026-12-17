import { ref } from 'vue';
import type { FeatureInfo, UserInfo, UserHonorRow } from './types';
import { DEFAULT_TZ_OFFSET_MINUTES } from './domain/siteClock';

// Shared API client for both the contestant OJ page and the admin console.
export const needsToken = ref(false);
export const needsAuth = ref(false);
export const token = ref(localStorage.getItem('acm-token') ?? '');
export const currentUser = ref<UserInfo>();
// 当前登录用户的勋章墙与警告数（/api/users/me 附带），退出即清空。
export const myHonors = ref<UserHonorRow[]>([]);
export const myWarnings = ref(0);
// 站点特性（开放端点 /api/features）：个人模式开关、站点显示名、注册通道是否开放、站点时区偏移。
// 登录页即需要（决定注册页签与文案），所以未登录也要能拉。
export const features = ref<FeatureInfo>({ personalMode: false, siteTitle: '', canRegister: true, tzOffsetMinutes: DEFAULT_TZ_OFFSET_MINUTES });
// 所有请求的唯一出口。除 FormData（上传题包：multipart 边界由浏览器生成，不能手写 Content-Type）外一律声明 JSON。
async function request(url: string, init: RequestInit = {}) {
  return fetch(url, { ...init, headers: init.body instanceof FormData ? init.headers : { 'Content-Type': 'application/json', ...init?.headers } });
}
export async function loadFeatures(): Promise<FeatureInfo> {
  const site = await request('/api/features').then(r => { if (!r.ok) throw new Error('请求失败'); return r.json(); });
  // 旧版服务端不下发 tzOffsetMinutes：回落到与服务端一致的默认值。
  features.value = { ...features.value, ...site, tzOffsetMinutes: typeof site.tzOffsetMinutes === 'number' ? site.tzOffsetMinutes : DEFAULT_TZ_OFFSET_MINUTES };
  if (features.value.siteTitle) document.title = features.value.siteTitle;
  return features.value;
}

export async function api<T>(url: string, init?: RequestInit): Promise<T> {
  const response = await request('/api' + url, init);
  if (response.status === 401) {
    // The server distinguishes the two gates by a machine-readable code (the message is only the
    // fallback for servers that predate it): management APIs want the shared token, contestant
    // APIs want a signed-in user.
    const body = await response.json().catch(() => ({} as { error?: string; code?: string }));
    const adminGate = body.code ? body.code === 'admin_token_required' : body.error === '需要访问令牌';
    if (adminGate) needsToken.value = true; else needsAuth.value = true;
    throw new Error(body.error || (adminGate ? '需要访问令牌' : '请先登录'));
  }
  if (!response.ok) { const body = await response.json().catch(() => ({})); throw new Error(body.error || `请求失败 (${response.status})，请检查网络后重试`); }
  return response.status === 204 || response.headers.get('content-length') === '0' ? undefined as T : response.json();
}
export async function loginRequest() {
  const response = await request('/api/auth', { method: 'POST', body: JSON.stringify({ token: token.value.trim() }) });
  if (!response.ok) throw new Error('令牌不正确');
  localStorage.setItem('acm-token', token.value.trim());
  needsToken.value = false;
}

// —— 用户会话：注册 / 登录 / 退出 / 当前用户 ——
export async function loadMe(): Promise<UserInfo | undefined> {
  const data = await request('/api/users/me').then(r => r.ok ? r.json() : { user: null }).catch(() => ({ user: null })) as { user: UserInfo | null; honors?: UserHonorRow[]; warnings?: number };
  currentUser.value = data.user ?? undefined;
  myHonors.value = data.honors ?? [];
  myWarnings.value = data.warnings ?? 0;
  return currentUser.value;
}
export async function registerUser(body: { studentId: string; name: string; email: string; password: string }): Promise<UserInfo> {
  const data = await request('/api/users/register', { method: 'POST', body: JSON.stringify(body) });
  const payload = await data.json().catch(() => ({}));
  if (!data.ok) throw new Error(payload.error || '注册失败');
  needsAuth.value = false;
  currentUser.value = payload.user;
  return payload.user as UserInfo;
}
export async function userLogin(studentId: string, password: string): Promise<UserInfo> {
  const data = await request('/api/users/login', { method: 'POST', body: JSON.stringify({ studentId, password }) });
  const payload = await data.json().catch(() => ({}));
  if (!data.ok) throw new Error(payload.error || '登录失败');
  needsAuth.value = false;
  currentUser.value = payload.user;
  return payload.user as UserInfo;
}
export async function userLogout() {
  const response=await request('/api/users/logout', { method: 'POST' });
  if (!response.ok) throw new Error('退出失败，请检查连接后重试');
  currentUser.value = undefined;
  myHonors.value = [];
  myWarnings.value = 0;
}
