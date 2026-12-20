<script setup>
import { onMounted, ref } from 'vue'
import { api, fmt, session } from '../api.js'

const users = ref([])
const campaigns = ref([])
const error = ref('')
const msg = ref('')
const editing = ref(null) // null = cerrado; {} = nuevo; usuario = editar
const form = ref({})
const roleText = { Admin: 'Administrador', Supervisor: 'Supervisor', Monitor: 'Monitor' }
const roleHelp = {
  Admin: 'Todo, incluido administrar usuarios',
  Supervisor: 'Inicia, detiene y ajusta campañas',
  Monitor: 'Solo ve',
}

async function load() {
  users.value = await api('/api/users')
  campaigns.value = await api('/api/campaigns')
}
onMounted(() => load().catch((e) => (error.value = e.message)))

function open(u) {
  error.value = ''
  msg.value = ''
  editing.value = u ?? {}
  form.value = u
    ? { userName: u.userName, displayName: u.displayName, role: u.role, active: u.active, campaigns: [...u.campaigns], password: '' }
    : { userName: '', displayName: '', role: 'Monitor', active: true, campaigns: [], password: '' }
}

async function save() {
  error.value = ''
  try {
    const f = form.value
    if (editing.value.userName) {
      await api(`/api/users/${encodeURIComponent(editing.value.userName)}`, {
        method: 'PUT',
        body: { displayName: f.displayName, role: f.role, active: f.active, campaigns: f.campaigns, password: f.password || null },
      })
      msg.value = `Usuario ${f.userName} actualizado.`
    } else {
      await api('/api/users', { method: 'POST', body: { userName: f.userName, displayName: f.displayName, role: f.role, password: f.password, campaigns: f.campaigns } })
      msg.value = `Usuario ${f.userName} creado.`
    }
    editing.value = null
    await load()
  } catch (e) {
    error.value = e.message
  }
}

async function remove(u) {
  if (!confirmDelete.value || confirmDelete.value !== u.userName) { confirmDelete.value = u.userName; return }
  confirmDelete.value = ''
  try {
    await api(`/api/users/${encodeURIComponent(u.userName)}`, { method: 'DELETE' })
    msg.value = `Usuario ${u.userName} borrado.`
    await load()
  } catch (e) {
    error.value = e.message
  }
}
const confirmDelete = ref('')
</script>

<template>
  <div class="page-head">
    <h1>Usuarios</h1>
    <button class="primary" @click="open(null)">Nuevo usuario</button>
  </div>
  <div v-if="error && !editing" class="alert">{{ error }}</div>
  <p v-if="msg" class="status good"><span class="dot"></span>{{ msg }}</p>

  <div v-if="editing" class="card" style="margin-bottom: 16px; max-width: 640px">
    <h2>{{ editing.userName ? `Editar ${editing.userName}` : 'Nuevo usuario' }}</h2>
    <form class="controls" @submit.prevent="save">
      <label v-if="!editing.userName" class="field">Usuario<input v-model="form.userName" required autocomplete="off" /></label>
      <label class="field">Nombre<input v-model="form.displayName" /></label>
      <label class="field">Rol
        <select v-model="form.role">
          <option v-for="(t, r) in roleText" :key="r" :value="r">{{ t }} — {{ roleHelp[r] }}</option>
        </select>
      </label>
      <fieldset v-if="form.role !== 'Admin'" class="camps">
        <legend class="small muted">Campañas que puede ver (ninguna marcada = todas)</legend>
        <label v-for="c in campaigns" :key="c.id" class="inline small"><input type="checkbox" :value="c.id" v-model="form.campaigns" />{{ c.name }}</label>
      </fieldset>
      <label class="field">{{ editing.userName ? 'Nueva contraseña (vacío = no cambia)' : 'Contraseña' }}
        <input v-model="form.password" type="password" autocomplete="new-password" :required="!editing.userName" />
      </label>
      <label v-if="editing.userName" class="switch"><input type="checkbox" v-model="form.active" />Activo</label>
      <div v-if="error" class="alert">{{ error }}</div>
      <div class="inline"><button class="primary">Guardar</button><button type="button" @click="editing = null">Cancelar</button></div>
    </form>
  </div>

  <div class="card">
    <table>
      <thead><tr><th>Usuario</th><th>Nombre</th><th>Rol</th><th>Campañas</th><th>Estado</th><th>Último acceso</th><th></th></tr></thead>
      <tbody>
        <tr v-for="u in users" :key="u.userName">
          <td>{{ u.userName }}</td><td>{{ u.displayName }}</td><td>{{ roleText[u.role] }}</td>
          <td class="small">{{ u.role === 'Admin' || !u.campaigns.length ? 'Todas' : u.campaigns.join(', ') }}</td>
          <td><span class="status" :class="u.active ? 'good' : 'off'"><span class="dot"></span>{{ u.active ? 'Activo' : 'Inactivo' }}</span></td>
          <td class="small">{{ fmt.datetime(u.lastLoginUtc) }}</td>
          <td><span class="inline">
            <button @click="open(u)">Editar</button>
            <button v-if="u.userName !== session.user.userName" class="danger" @click="remove(u)">
              {{ confirmDelete === u.userName ? '¿Borrar? Clic otra vez' : 'Borrar' }}
            </button>
          </span></td>
        </tr>
      </tbody>
    </table>
  </div>
</template>

<style scoped>
.camps { border: 1px solid var(--border); border-radius: 8px; display: flex; flex-wrap: wrap; gap: 8px 16px; padding: 10px 12px; }
</style>
