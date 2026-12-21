<script setup>
import { onMounted, ref } from 'vue'
import { api, session } from '../api.js'

const rows = ref([])
const error = ref('')
onMounted(async () => {
  try { rows.value = await api('/api/config/campaigns') } catch (e) { error.value = e.message }
})
</script>

<template>
  <div class="page-head">
    <div>
      <h1>Parámetros</h1>
      <p class="muted small" style="margin: 4px 0 0">Lo que antes se cambiaba en el código de panoramix.vb y había que recompilar.</p>
    </div>
    <RouterLink v-if="session.user.canAdmin" to="/parametros/nueva" class="btn primary" style="text-decoration: none">Nueva campaña</RouterLink>
  </div>
  <div v-if="error" class="alert">{{ error }}</div>
  <div class="card">
    <table>
      <thead>
        <tr><th>Campaña</th><th>campaign</th><th>asteriskNodeIP</th><th>asterisknodeid</th><th>centroPrecarga</th><th>campaniaCtroCosto</th><th>Estado</th><th></th></tr>
      </thead>
      <tbody>
        <tr v-for="r in rows" :key="r.config.id">
          <td><strong>{{ r.config.displayName }}</strong><div class="muted small">{{ r.config.id }}</div></td>
          <td>{{ r.config.predictivoCampaign || r.config.id }}</td>
          <td>{{ r.config.asteriskHost || '—' }}</td>
          <td>{{ r.config.asteriskNodeId }}</td>
          <td>{{ r.config.center || '—' }}</td>
          <td>{{ r.config.costCenter || '—' }}</td>
          <td>
            <span class="status" :class="r.running ? 'good' : 'off'"><span class="dot"></span>{{ r.running ? 'Marcando' : r.activeCalls ? `${r.activeCalls} llamadas` : 'Detenida' }}</span>
          </td>
          <td><RouterLink :to="`/parametros/${r.config.id}`">{{ session.user.canAdmin ? 'Editar' : 'Ver' }}</RouterLink></td>
        </tr>
      </tbody>
    </table>
    <div v-if="!rows.length && !error" class="empty">No hay campañas configuradas.</div>
  </div>
</template>
