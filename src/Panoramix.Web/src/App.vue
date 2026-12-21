<script setup>
import { watch as vueWatch } from 'vue'
import { useRouter } from 'vue-router'
import { session, api, live, connectLive, disconnectLive } from './api.js'

const router = useRouter()

// Si la sesion se cae (401 en cualquier llamada), regresa al login.
vueWatch(() => session.user, (u, old) => {
  if (!u && old) router.push('/login')
  if (u) connectLive() // tiempo real activo en todas las pantallas
}, { immediate: true })

async function logout() {
  await api('/api/auth/logout', { method: 'POST' }).catch(() => {})
  await disconnectLive()
  session.user = null
  router.push('/login')
}

const roleText = { Admin: 'Administrador', Supervisor: 'Supervisor', Monitor: 'Monitor' }
</script>

<template>
  <header v-if="session.user" class="app-header">
    <span class="brand">Panoramix</span>
    <nav class="nav">
      <RouterLink to="/" exact-active-class="router-link-active">Campañas</RouterLink>
      <RouterLink v-if="session.user.canControl" to="/parametros">Parámetros</RouterLink>
      <RouterLink v-if="session.user.canControl" to="/bitacora">Bitácora</RouterLink>
      <RouterLink v-if="session.user.canAdmin" to="/usuarios">Usuarios</RouterLink>
    </nav>
    <div class="user-box">
      <span class="status" :class="live.state === 'conectado' ? 'good' : live.state === 'desconectado' ? 'critical' : 'warning'"
            :title="'Tiempo real: ' + live.state"><span class="dot"></span>{{ live.state === 'conectado' ? 'En vivo' : live.state }}</span>
      <RouterLink to="/cuenta">{{ session.user.displayName }}</RouterLink>
      <span>{{ roleText[session.user.role] }}</span>
      <button @click="logout">Salir</button>
    </div>
  </header>
  <main v-if="session.checked">
    <RouterView />
  </main>
</template>
