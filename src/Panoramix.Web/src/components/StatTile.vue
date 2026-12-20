<script setup>
defineProps({ label: String, value: [String, Number], hint: String })
</script>

<template>
  <div class="tile card">
    <div class="label">{{ label }}</div>
    <div class="value">{{ value }}</div>
    <div v-if="hint" class="hint">{{ hint }}</div>
  </div>
</template>

<style scoped>
.tile { padding: 14px 16px; }
.label { font-size: 0.85rem; color: var(--text-secondary); }
.value { font-size: 1.6rem; font-weight: 600; margin-top: 4px; }
.hint { font-size: 0.8rem; color: var(--text-secondary); margin-top: 2px; }
</style>
