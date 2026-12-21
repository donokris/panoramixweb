// Llamadas a la API del motor. Toda peticion que cambia algo lleva X-Panoramix (proteccion CSRF).
import { reactive } from 'vue'
import * as signalR from '@microsoft/signalr'

export const session = reactive({ user: null, checked: false })

export class ApiError extends Error {
  constructor(status, message) {
    super(message)
    this.status = status
  }
}

export async function api(path, { method = 'GET', body } = {}) {
  const res = await fetch(path, {
    method,
    credentials: 'same-origin',
    headers: {
      ...(body !== undefined ? { 'Content-Type': 'application/json' } : {}),
      ...(method !== 'GET' ? { 'X-Panoramix': '1' } : {}),
    },
    body: body !== undefined ? JSON.stringify(body) : undefined,
  })
  if (res.status === 401 && path !== '/api/auth/login') {
    session.user = null
    throw new ApiError(401, 'Tu sesion termino. Vuelve a entrar.')
  }
  if (res.status === 204) return null
  const data = await res.json().catch(() => null)
  if (!res.ok) {
    const msg = data?.detail || data?.title ||
      (res.status === 403 ? 'Tu rol no permite esta accion.' : res.status === 429 ? 'Demasiados intentos. Espera unos minutos.' : `Error ${res.status}`)
    throw new ApiError(res.status, msg)
  }
  return data
}

export async function loadSession() {
  try {
    session.user = await api('/api/auth/me')
  } catch {
    session.user = null
  }
  session.checked = true
}

// ---------------- Tiempo real (SignalR) ----------------

let connection = null
const handlers = { snapshot: new Set(), summary: new Set(), state: new Set() }
export const live = reactive({ state: 'desconectado' })

function setState(s) {
  live.state = s
}

export async function connectLive() {
  if (connection) return connection
  connection = new signalR.HubConnectionBuilder()
    .withUrl('/hubs/campaigns')
    .withAutomaticReconnect([0, 2000, 5000, 10000, 20000, 30000])
    .build()
  connection.on('snapshot', (s) => handlers.snapshot.forEach((h) => h(s)))
  connection.on('summary', (s) => handlers.summary.forEach((h) => h(s)))
  connection.onreconnecting(() => setState('reconectando'))
  connection.onreconnected(() => {
    setState('conectado')
    handlers.state.forEach((h) => h('reconnected'))
  })
  connection.onclose(() => setState('desconectado'))
  setState('conectando')
  try {
    await connection.start()
    setState('conectado')
  } catch {
    setState('desconectado')
  }
  return connection
}

export async function disconnectLive() {
  if (connection) await connection.stop()
  connection = null
}

export function onLive(event, handler) {
  handlers[event].add(handler)
  return () => handlers[event].delete(handler)
}

export async function watch(campaignId) {
  const c = await connectLive()
  if (c.state === signalR.HubConnectionState.Connected) await c.invoke('Watch', campaignId)
}

export async function refreshList() {
  const c = await connectLive()
  if (c.state === signalR.HubConnectionState.Connected) await c.invoke('SubscribeList').catch(() => {})
}

export async function unwatch(campaignId) {
  if (connection?.state === signalR.HubConnectionState.Connected) await connection.invoke('Unwatch', campaignId).catch(() => {})
}

// ---------------- Formato ----------------

export const fmt = {
  int: (n) => (n ?? 0).toLocaleString('es-MX'),
  pct: (n) => `${Math.round(n ?? 0)}%`,
  dec: (n, d = 3) => (n ?? 0).toLocaleString('es-MX', { maximumFractionDigits: d }),
  // Factor de overdial: el crucero usa valores muy chicos (0.0001), se muestran con 3 cifras significativas.
  factor: (n) => (Math.abs(n ?? 0) > 0 && Math.abs(n) < 0.01 ? Number(n).toPrecision(2) : (n ?? 0).toLocaleString('es-MX', { maximumFractionDigits: 3 })),
  secs(s) {
    const t = Math.max(0, Math.floor(s ?? 0))
    return `${Math.floor(t / 60)}:${String(t % 60).padStart(2, '0')}`
  },
  time: (iso) => new Date(iso).toLocaleTimeString('es-MX', { hour: '2-digit', minute: '2-digit' }),
  datetime: (iso) => (iso ? new Date(iso).toLocaleString('es-MX', { dateStyle: 'short', timeStyle: 'medium' }) : '—'),
}

export const agentStatusText = { Swarn: 'Firmado', Avail: 'Disponible', JoinReq: 'Uniendo', JoinAck: 'En llamada' }
export const callStatusText = {
  Started: 'Iniciando', Allocate: 'Pidiendo registro', CallReq: 'Pidiendo id', CallAck: 'Marcando', SesProgress: 'Progreso',
  Ringing: 'Timbrando', Up: 'Contestada', Joining: 'Uniendo', Joined: 'Con agente', SecJoin: 'Validacion', Down: 'Terminada',
  Failed: 'Fallida', Grabad: 'Grabadora',
}
