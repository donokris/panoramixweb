<script setup>
import { onMounted, ref } from 'vue'
import { api, fmt } from '../api.js'

const rows = ref([])
const campaigns = ref([])
const filter = ref('')
const error = ref('')
const actionText = {
  iniciar: 'Inició', detener: 'Detuvo', 'control-crucero': 'Control de crucero', overdial: 'Overdial', timbrado: 'Colgador',
  balanceo: 'Balanceo', grabadora: 'Grabadora', 'reset-contestacion': 'Reset contestación', login: 'Entró',
  'login-fallido': 'Intento fallido de entrada', 'cambio-contrasena': 'Cambió su contraseña', 'crear-usuario': 'Creó usuario',
  'editar-usuario': 'Editó usuario', 'borrar-usuario': 'Borró usuario',
  parametro: 'Cambió parámetro', 'crear-campania': 'Creó campaña', 'borrar-campania': 'Borró campaña',
}

async function load() {
  try {
    rows.value = await api(`/api/audit?take=500${filter.value ? `&campaign=${encodeURIComponent(filter.value)}` : ''}`)
  } catch (e) {
    error.value = e.message
  }
}
onMounted(async () => {
  campaigns.value = await api('/api/campaigns').catch(() => [])
  load()
})
</script>

<template>
  <div class="page-head">
    <h1>Bitácora</h1>
    <div class="inline">
      <select v-model="filter" @change="load">
        <option value="">Todo</option>
        <option v-for="c in campaigns" :key="c.id" :value="c.id">{{ c.name }}</option>
      </select>
      <button @click="load">Actualizar</button>
    </div>
  </div>
  <div v-if="error" class="alert">{{ error }}</div>
  <div class="card">
    <div class="table-wrap" style="max-height: 70vh">
      <table>
        <thead><tr><th>Fecha</th><th>Usuario</th><th>Acción</th><th>Sobre</th><th>Detalle</th></tr></thead>
        <tbody>
          <tr v-for="(r, i) in rows" :key="i">
            <td class="small">{{ fmt.datetime(r.utc) }}</td><td>{{ r.user }}</td><td>{{ actionText[r.action] ?? r.action }}</td>
            <td>{{ r.target }}</td><td class="small">{{ r.detail }}</td>
          </tr>
        </tbody>
      </table>
      <div v-if="!rows.length" class="empty">Sin movimientos.</div>
    </div>
  </div>
</template>
