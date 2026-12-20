<script setup>
import { ref } from 'vue'
import { api, session } from '../api.js'

const current = ref('')
const next = ref('')
const repeat = ref('')
const msg = ref('')
const error = ref('')

async function change() {
  msg.value = ''
  error.value = ''
  if (next.value !== repeat.value) { error.value = 'Las contraseñas nuevas no coinciden.'; return }
  try {
    await api('/api/auth/password', { method: 'POST', body: { current: current.value, new: next.value } })
    msg.value = 'Contraseña actualizada.'
    current.value = next.value = repeat.value = ''
  } catch (e) {
    error.value = e.message
  }
}
</script>

<template>
  <div class="page-head"><h1>Mi cuenta</h1></div>
  <div class="card" style="max-width: 420px">
    <p><strong>{{ session.user.displayName }}</strong> <span class="muted">({{ session.user.userName }})</span></p>
    <form class="controls" @submit.prevent="change">
      <h2>Cambiar contraseña</h2>
      <label class="field">Actual<input v-model="current" type="password" autocomplete="current-password" required /></label>
      <label class="field">Nueva (10 caracteres o más, con letras y números)<input v-model="next" type="password" autocomplete="new-password" required /></label>
      <label class="field">Repite la nueva<input v-model="repeat" type="password" autocomplete="new-password" required /></label>
      <div v-if="error" class="alert">{{ error }}</div>
      <p v-if="msg" class="status good"><span class="dot"></span>{{ msg }}</p>
      <button class="primary">Guardar</button>
    </form>
  </div>
</template>
