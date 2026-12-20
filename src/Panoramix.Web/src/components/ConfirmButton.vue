<script setup>
// Boton de dos pasos para acciones que afectan la marcacion (iniciar, detener, reset).
import { ref } from 'vue'
const props = defineProps({ label: String, question: String, kind: { type: String, default: '' }, disabled: Boolean })
const emit = defineEmits(['confirm'])
const asking = ref(false)
function yes() { asking.value = false; emit('confirm') }
</script>

<template>
  <span class="inline">
    <button v-if="!asking" :class="props.kind" :disabled="props.disabled" @click="asking = true">{{ props.label }}</button>
    <template v-else>
      <span class="small">{{ props.question }}</span>
      <button :class="props.kind" @click="yes">Sí</button>
      <button @click="asking = false">No</button>
    </template>
  </span>
</template>
