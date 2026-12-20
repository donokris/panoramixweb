<script setup>
import { onBeforeUnmount, onMounted, reactive, ref } from 'vue'
import { api, connectLive, onLive, fmt } from '../api.js'

const list = ref([])
const live = reactive({})
const error = ref('')
let off

onMounted(async () => {
  try {
    list.value = await api('/api/campaigns')
  } catch (e) {
    error.value = e.message
  }
  off = onLive('summary', (s) => (live[s.id] = s))
  connectLive()
})
onBeforeUnmount(() => off?.())

const dropPct = (s) => (s.joined ? (s.dropped / s.joined) * 100 : 0)
</script>

<template>
  <div class="page-head"><h1>Campañas</h1></div>
  <div v-if="error" class="alert">{{ error }}</div>
  <div v-else-if="!list.length" class="card empty">No tienes campañas asignadas. Pídele acceso a un administrador.</div>
  <div class="grid cards">
    <RouterLink v-for="c in list" :key="c.id" :to="`/campanias/${c.id}`" class="card camp">
      <div class="camp-head">
        <strong>{{ c.name }}</strong>
        <template v-if="live[c.id]">
          <span class="status" :class="live[c.id].enabled ? 'good' : 'off'"><span class="dot"></span>{{ live[c.id].enabled ? 'Marcando' : 'Detenida' }}</span>
        </template>
      </div>
      <template v-if="live[c.id]">
        <div class="big">{{ fmt.pct(live[c.id].answerRate) }} <span class="muted small">contestación</span></div>
        <dl>
          <div><dt>Disponibles</dt><dd>{{ live[c.id].avail }} de {{ live[c.id].signed }}</dd></div>
          <div><dt>Llamadas activas</dt><dd>{{ live[c.id].activeCalls }}</dd></div>
          <div><dt>Completadas</dt><dd>{{ fmt.int(live[c.id].joined) }}</dd></div>
          <div><dt>Sin agente</dt><dd>{{ fmt.int(live[c.id].dropped) }} ({{ dropPct(live[c.id]).toFixed(1) }}%)</dd></div>
        </dl>
        <span v-if="!live[c.id].asteriskConnected" class="status critical small"><span class="dot"></span>Sin conexión con Asterisk</span>
        <span v-else-if="live[c.id].cruiseControl" class="muted small">Control de crucero encendido</span>
      </template>
      <div v-else class="muted small">Esperando datos…</div>
    </RouterLink>
  </div>
</template>

<style scoped>
.camp { text-decoration: none; color: inherit; display: grid; gap: 10px; }
.camp:hover { border-color: var(--accent); }
.camp-head { display: flex; justify-content: space-between; align-items: center; gap: 8px; }
.big { font-size: 2rem; font-weight: 600; }
dl { display: grid; grid-template-columns: 1fr 1fr; gap: 6px 16px; margin: 0; }
dt { font-size: 0.8rem; color: var(--text-secondary); }
dd { margin: 0; font-weight: 500; }
</style>
