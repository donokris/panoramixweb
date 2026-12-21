<script setup>
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { api, onLive, watch, unwatch, session, fmt, agentStatusText, callStatusText } from '../api.js'
import StatTile from '../components/StatTile.vue'
import AnswerChart from '../components/AnswerChart.vue'
import ConfirmButton from '../components/ConfirmButton.vue'

const props = defineProps({ id: String })
const s = ref(null)
const history = ref([])
const info = ref(null)
const error = ref('')
const toast = ref('')
const busy = ref(false)
const overdialInput = ref('')
const agentTab = ref('Avail')
const paused = ref(false)
const showInfo = ref(false)
let offSnap, offState, historyTimer, toastTimer

const canControl = computed(() => session.user?.canControl)

onMounted(async () => {
  try {
    s.value = await api(`/api/campaigns/${props.id}`)
    overdialInput.value = String(s.value.overdialFactor)
  } catch (e) {
    error.value = e.status === 404 ? 'La campaña no existe o no tienes acceso.' : e.message
    return
  }
  offSnap = onLive('snapshot', (snap) => { if (snap.id === s.value?.id && !paused.value) s.value = snap })
  offState = onLive('state', () => watch(props.id))
  watch(props.id).catch(() => {})
  loadHistory()
  historyTimer = setInterval(loadHistory, 10000)
  info.value = await api(`/api/campaigns/${props.id}/info`).catch(() => null)
})
onBeforeUnmount(() => {
  offSnap?.(); offState?.(); clearInterval(historyTimer); clearTimeout(toastTimer)
  unwatch(props.id)
})

async function loadHistory() {
  history.value = await api(`/api/campaigns/${props.id}/history`).catch(() => history.value)
}

function notify(text) {
  toast.value = text
  clearTimeout(toastTimer)
  toastTimer = setTimeout(() => (toast.value = ''), 3000)
}

async function act(path, method, body, okText) {
  busy.value = true
  try {
    s.value = await api(`/api/campaigns/${props.id}/${path}`, { method, body })
    if (okText) notify(okText)
  } catch (e) {
    notify(e.message)
  } finally {
    busy.value = false
  }
}

const start = () => act('start', 'POST', undefined, 'Campaña iniciada')
const stop = () => act('stop', 'POST', undefined, 'Campaña detenida')
const setCruise = (on) => act('cruise', 'PUT', { on }, on ? 'Control de crucero encendido' : 'Control de crucero apagado')
const setRecording = (on) => act('recording', 'PUT', { on }, on ? 'Grabadora encendida' : 'Grabadora apagada')
const setRinging = (v) => act('max-ringing', 'PUT', { value: Number(v) }, `Timbrado: ${v} s`)
const setBalance = (v) => act('carrier-balance', 'PUT', { value: v }, 'Balanceo actualizado')
const reset = () => act('counters/reset', 'POST', undefined, 'Contestación reiniciada')
function applyOverdial() {
  const v = Number(String(overdialInput.value).replace(',', '.'))
  if (!Number.isFinite(v)) { notify('Escribe un número'); return }
  act('overdial', 'PUT', { value: v }, `Overdial: ${v}`)
}

const c = computed(() => s.value?.counters ?? {})
const dropPct = computed(() => (c.value.joined ? ((c.value.dropped / c.value.joined) * 100).toFixed(1) : '0.0'))
const agentsBy = computed(() => {
  const g = { Avail: [], Swarn: [], Joined: [] }
  for (const a of s.value?.agents ?? []) (a.status === 'Avail' ? g.Avail : a.status === 'Swarn' ? g.Swarn : g.Joined).push(a)
  g.Avail.sort((a, b) => b.seconds - a.seconds)
  return g
})
const ringingOptions = [19, 20, 22, 24, 26, 28, 30, 32]
</script>

<template>
  <div v-if="error" class="alert">{{ error }}</div>
  <template v-else-if="s">
    <div class="page-head">
      <div>
        <RouterLink to="/" class="small">← Campañas</RouterLink>
        <h1>{{ s.name }}</h1>
        <div class="inline small" style="margin-top: 4px">
          <span class="status" :class="s.enabled ? 'good' : 'off'"><span class="dot"></span>{{ s.enabled ? 'Marcando' : 'Detenida' }}</span>
          <span class="status" :class="s.asteriskConnected ? 'good' : 'critical'"><span class="dot"></span>Asterisk {{ s.asteriskConnected ? 'conectado' : 'sin conexión' }}</span>
          <button class="link small" @click="showInfo = !showInfo">Datos de conexión</button>
        </div>
      </div>
      <div v-if="canControl" class="inline">
        <ConfirmButton v-if="!s.enabled" label="Iniciar" question="¿Iniciar la marcación?" kind="primary" :disabled="busy" @confirm="start" />
        <ConfirmButton v-else label="Detener" question="¿Detener la marcación?" kind="danger" :disabled="busy" @confirm="stop" />
      </div>
    </div>

    <div v-if="showInfo && info" class="card info small">
      <span>Nodo {{ info.asteriskNodeId }} · Asterisk {{ info.asteriskHost }}</span><span>Predictivo: {{ info.predictivo }}</span>
      <span v-if="info.gateways">Gateways: {{ info.gateways }}</span>
      <span>Carrier 1: {{ info.carrier1 }}</span><span>Carrier 2: {{ info.carrier2 }}</span>
      <span>Canales: {{ info.maxLines }}</span><span>Centro: {{ info.center }}</span><span>Centro de costo: {{ info.costCenter }}</span>
      <span>Modo: {{ info.dialMode }}</span><span>Retardo entre llamadas: {{ info.interDialingDelayMs }} ms</span>
    </div>

    <div class="grid two">
      <div class="grid">
        <div class="grid tiles">
          <StatTile label="Contestación" :value="fmt.pct(s.answerRate)" />
          <StatTile label="Disponibles" :value="`${agentsBy.Avail.length} de ${s.agents.length}`" />
          <StatTile label="Llamadas activas" :value="s.calls.length" :hint="`${s.callsInProcess} en proceso`" />
          <StatTile label="Completadas" :value="fmt.int(c.joined)" />
          <StatTile label="Sin agente" :value="fmt.int(c.dropped)" :hint="`${dropPct}% de las completadas`" />
          <StatTile label="Registros usados" :value="fmt.int(c.requested)" />
        </div>
        <div class="card"><AnswerChart :points="history" /></div>
      </div>

      <div class="card controls">
        <h2>Controles</h2>
        <p v-if="!canControl" class="muted small">Tu rol es de solo lectura.</p>
        <div class="control-row">
          <label class="switch"><input type="checkbox" :checked="s.cruiseControl" :disabled="!canControl || busy" @change="setCruise($event.target.checked)" />Control de crucero</label>
        </div>
        <div class="control-row">
          <label class="field">Factor de overdial
            <span class="inline">
              <input v-model="overdialInput" inputmode="decimal" style="width: 100px" :disabled="!canControl || s.cruiseControl" />
              <button :disabled="!canControl || s.cruiseControl || busy" @click="applyOverdial">Aplicar</button>
            </span>
          </label>
          <div class="small muted" style="text-align: right">Actual<br /><strong>{{ fmt.factor(s.overdialFactor) }}</strong></div>
        </div>
        <p v-if="s.cruiseControl" class="small muted" style="margin: -6px 0 0">Con crucero encendido el motor ajusta el overdial solo.</p>
        <label class="field">Colgador (timbrado máximo)
          <select :value="s.maxRingingSeconds" :disabled="!canControl || busy" @change="setRinging($event.target.value)">
            <option v-for="o in ringingOptions" :key="o" :value="o">{{ o }} segundos</option>
          </select>
        </label>
        <label class="field">Balanceo de carriers
          <select :value="s.carrierBalance" :disabled="!canControl || busy" @change="setBalance($event.target.value)">
            <option value="Both">Ambos (alternado)</option><option value="C1">Solo carrier 1</option><option value="C2">Solo carrier 2</option>
          </select>
        </label>
        <label class="switch"><input type="checkbox" :checked="s.recording" :disabled="!canControl || busy" @change="setRecording($event.target.checked)" />Grabadora</label>
        <div v-if="canControl" class="control-row">
          <span class="small muted">Reinicia registros, completadas y sin agente</span>
          <ConfirmButton label="Reset contestación" question="¿Reiniciar?" :disabled="busy" @confirm="reset" />
        </div>
        <details class="small">
          <summary class="muted">Detalle de colgados</summary>
          <table>
            <tbody>
              <tr><td>Colgado antes de ringback</td><td class="num">{{ fmt.int(c.errors) }}</td></tr>
              <tr><td>Ringback menos de 25 s</td><td class="num">{{ fmt.int(c.noAnswer) }}</td></tr>
              <tr><td>Ringback 25 s o más</td><td class="num">{{ fmt.int(c.noAnswerPlus25) }}</td></tr>
              <tr><td>Grabadoras (menos de 2 s)</td><td class="num">{{ fmt.int(c.answeringMachine) }}</td></tr>
              <tr><td>Buzón (causa 21)</td><td class="num">{{ fmt.int(c.rejected) }}</td></tr>
              <tr><td>Causa 31 o mayor</td><td class="num">{{ fmt.int(c.cause31Plus) }}</td></tr>
              <tr><td>Reintentos (17 y 19)</td><td class="num">{{ fmt.int(c.retry) }}</td></tr>
            </tbody>
          </table>
          <p class="muted">Motor: mín. avail {{ s.availCountMin }} · calculadas {{ s.lastStartCalls }} · válvula {{ s.valve }} · en marcado {{ s.callsInCallAck }}</p>
        </details>
      </div>
    </div>

    <div class="grid two" style="margin-top: 16px">
      <div class="card">
        <div class="chart-head">
          <h2>Llamadas activas ({{ s.calls.length }})</h2>
          <label class="switch small"><input type="checkbox" v-model="paused" />Pausar vista</label>
        </div>
        <div class="table-wrap">
          <table>
            <thead><tr><th>Estado</th><th class="num">Tiempo</th><th>Teléfono</th><th>Registro</th><th>Agente</th><th>Canal</th></tr></thead>
            <tbody>
              <tr v-for="x in s.calls" :key="x.id">
                <td>{{ callStatusText[x.status] ?? x.status }}</td><td class="num">{{ fmt.secs(x.seconds) }}</td>
                <td>{{ x.phone }}</td><td>{{ x.leadId }}</td><td>{{ x.agent }}</td><td class="small muted">{{ x.channel }}</td>
              </tr>
            </tbody>
          </table>
          <div v-if="!s.calls.length" class="empty">Sin llamadas en este momento.</div>
        </div>
      </div>
      <div class="card">
        <h2>Agentes ({{ s.agents.length }})</h2>
        <div class="tabs">
          <button :class="{ active: agentTab === 'Avail' }" @click="agentTab = 'Avail'">Disponibles {{ agentsBy.Avail.length }}</button>
          <button :class="{ active: agentTab === 'Swarn' }" @click="agentTab = 'Swarn'">Firmados {{ agentsBy.Swarn.length }}</button>
          <button :class="{ active: agentTab === 'Joined' }" @click="agentTab = 'Joined'">En llamada {{ agentsBy.Joined.length }}</button>
        </div>
        <div class="table-wrap">
          <table>
            <thead><tr><th>Agente</th><th>Estado</th><th class="num">Tiempo</th><th>Meetme</th></tr></thead>
            <tbody>
              <tr v-for="a in agentsBy[agentTab]" :key="a.employeeId">
                <td>{{ a.name }}</td><td>{{ agentStatusText[a.status] }}</td><td class="num">{{ fmt.secs(a.seconds) }}</td><td>{{ a.meetme }}</td>
              </tr>
            </tbody>
          </table>
          <div v-if="!agentsBy[agentTab].length" class="empty">Nadie en este estado.</div>
        </div>
      </div>
    </div>
    <div v-if="toast" class="toast" role="status">{{ toast }}</div>
  </template>
</template>

<style scoped>
.info { display: flex; flex-wrap: wrap; gap: 6px 20px; margin-bottom: 16px; }
.chart-head { display: flex; justify-content: space-between; align-items: baseline; }
</style>
