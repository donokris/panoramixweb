<script setup>
import { ref } from 'vue'
import { useRoute, useRouter } from 'vue-router'
import { api, session } from '../api.js'

const route = useRoute()
const router = useRouter()
const userName = ref('')
const password = ref('')
const error = ref('')
const busy = ref(false)

async function submit() {
  error.value = ''
  busy.value = true
  try {
    session.user = await api('/api/auth/login', { method: 'POST', body: { userName: userName.value, password: password.value } })
    router.push(typeof route.query.next === 'string' && route.query.next.startsWith('/') ? route.query.next : '/')
  } catch (e) {
    error.value = e.message
  } finally {
    busy.value = false
  }
}
</script>

<template>
  <div class="login">
    <form class="card" @submit.prevent="submit">
      <h1>Panoramix</h1>
      <p class="muted">Marcador predictivo</p>
      <label class="field">Usuario<input v-model="userName" autocomplete="username" required autofocus /></label>
      <label class="field">Contraseña<input v-model="password" type="password" autocomplete="current-password" required /></label>
      <div v-if="error" class="alert" role="alert">{{ error }}</div>
      <button class="primary" :disabled="busy">{{ busy ? 'Entrando…' : 'Entrar' }}</button>
    </form>
  </div>
</template>

<style scoped>
.login { min-height: 80vh; display: grid; place-items: center; }
form { width: 340px; display: grid; gap: 14px; padding: 28px; }
</style>
