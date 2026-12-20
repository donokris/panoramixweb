<script setup>
// Contestacion (%) de la ultima hora. Una serie, sin leyenda; tooltip con crosshair y vista de tabla.
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { fmt } from '../api.js'

const props = defineProps({ points: { type: Array, default: () => [] } })
const box = ref(null)
const width = ref(600)
const height = 220
const pad = { top: 12, right: 16, bottom: 26, left: 40 }
const hover = ref(null)
const showTable = ref(false)
let ro

onMounted(() => {
  ro = new ResizeObserver(([e]) => (width.value = Math.max(280, e.contentRect.width)))
  ro.observe(box.value)
})
onBeforeUnmount(() => ro?.disconnect())

const pts = computed(() => props.points.map((p) => ({ t: new Date(p.utc).getTime(), v: p.answerRate, raw: p })))
const xs = computed(() => {
  if (pts.value.length < 2) return null
  const t0 = pts.value[0].t
  const t1 = pts.value[pts.value.length - 1].t
  return (t) => pad.left + ((t - t0) / Math.max(1, t1 - t0)) * (width.value - pad.left - pad.right)
})
const y = (v) => pad.top + (1 - Math.min(100, Math.max(0, v)) / 100) * (height - pad.top - pad.bottom)
const path = computed(() => (xs.value ? pts.value.map((p, i) => `${i ? 'L' : 'M'}${xs.value(p.t).toFixed(1)},${y(p.v).toFixed(1)}`).join('') : ''))
const ticks = [0, 25, 50, 75, 100]
const xTicks = computed(() => {
  if (!xs.value) return []
  const n = Math.min(5, pts.value.length)
  return Array.from({ length: n }, (_, i) => pts.value[Math.round((i * (pts.value.length - 1)) / Math.max(1, n - 1))])
})

function move(e) {
  if (!xs.value) return
  const r = box.value.getBoundingClientRect()
  const x = e.clientX - r.left
  let best = pts.value[0]
  for (const p of pts.value) if (Math.abs(xs.value(p.t) - x) < Math.abs(xs.value(best.t) - x)) best = p
  hover.value = best
}
</script>

<template>
  <div class="chart">
    <div class="chart-head">
      <h2>Contestación, última hora</h2>
      <button class="link small" @click="showTable = !showTable">{{ showTable ? 'Ver gráfica' : 'Ver tabla' }}</button>
    </div>
    <div v-show="!showTable" ref="box" class="plot" @pointermove="move" @pointerleave="hover = null">
      <div v-if="pts.length < 2" class="empty">La gráfica se llena con un punto cada 10 segundos.</div>
      <svg v-else :width="width" :height="height" role="img" aria-label="Porcentaje de contestación en la última hora">
        <g v-for="t in ticks" :key="t">
          <line :x1="pad.left" :x2="width - pad.right" :y1="y(t)" :y2="y(t)" class="grid" />
          <text :x="pad.left - 8" :y="y(t) + 4" class="tick" text-anchor="end">{{ t }}%</text>
        </g>
        <text v-for="(p, i) in xTicks" :key="p.t" :x="xs(p.t)" :y="height - 6" class="tick"
              :text-anchor="i === 0 ? 'start' : i === xTicks.length - 1 ? 'end' : 'middle'">{{ fmt.time(p.raw.utc) }}</text>
        <path :d="path" class="line" />
        <g v-if="hover">
          <line :x1="xs(hover.t)" :x2="xs(hover.t)" :y1="pad.top" :y2="height - pad.bottom" class="cross" />
          <circle :cx="xs(hover.t)" :cy="y(hover.v)" r="5" class="marker" />
        </g>
      </svg>
      <div v-if="hover" class="tip" :style="{ left: Math.min(xs(hover.t) + 12, width - 170) + 'px' }">
        <strong>{{ fmt.pct(hover.v) }}</strong> contestación
        <div class="muted small">{{ fmt.time(hover.raw.utc) }} · {{ hover.raw.avail }} disponibles de {{ hover.raw.signed }}</div>
      </div>
    </div>
    <div v-if="showTable" class="table-wrap">
      <table>
        <thead><tr><th>Hora</th><th class="num">Contestación</th><th class="num">Disponibles</th><th class="num">Firmados</th><th class="num">Activas</th></tr></thead>
        <tbody>
          <tr v-for="p in [...pts].reverse()" :key="p.t">
            <td>{{ fmt.time(p.raw.utc) }}</td><td class="num">{{ fmt.pct(p.v) }}</td>
            <td class="num">{{ p.raw.avail }}</td><td class="num">{{ p.raw.signed }}</td><td class="num">{{ p.raw.active }}</td>
          </tr>
        </tbody>
      </table>
    </div>
  </div>
</template>

<style scoped>
.chart-head { display: flex; justify-content: space-between; align-items: baseline; }
.plot { position: relative; }
svg { display: block; }
.grid { stroke: var(--grid); stroke-width: 1; }
.tick { fill: var(--text-secondary); font-size: 11px; font-variant-numeric: tabular-nums; }
.line { fill: none; stroke: var(--series-1); stroke-width: 2; stroke-linejoin: round; stroke-linecap: round; }
.cross { stroke: var(--text-secondary); stroke-width: 1; stroke-dasharray: 3 3; }
.marker { fill: var(--series-1); stroke: var(--surface-1); stroke-width: 2; }
.tip { position: absolute; top: 8px; background: var(--surface-1); border: 1px solid var(--border); border-radius: 8px; padding: 6px 10px; pointer-events: none; white-space: nowrap; box-shadow: 0 2px 8px rgb(0 0 0 / 0.08); }
</style>
