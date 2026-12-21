<script setup>
// Parametros de una campania. Cada campo muestra el nombre que tenia en panoramix.vb.
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import { useRouter } from 'vue-router'
import { api, session, refreshList } from '../api.js'
import ConfirmButton from '../components/ConfirmButton.vue'

const props = defineProps({ id: String })
const router = useRouter()
const isNew = computed(() => !props.id)
const canEdit = computed(() => session.user?.canAdmin)

const form = ref(null)
const meta = ref({ hasAsteriskSecret: false, running: false, idle: true, activeCalls: 0 })
const errors = ref([])
const saved = ref('')
const busy = ref(false)

const blank = () => ({
  id: '', displayName: '', predictivoCampaign: '', campaignNumber: '1', center: '', costCenter: '',
  dialerLinkBaseUrl: 'http://', click2DialBaseUrl: 'http://', allocateBaseUrl: 'http://',
  useTomcatPreAvail: false, tomcatBaseUrl: '',
  asteriskHost: '', asteriskNodeId: '', asteriskEventsPort: 5038, asteriskCommandsPort: 5039, asteriskUser: '', asteriskSecret: '',
  gatewayInfo: '', carrier1: { prefix: 'SIP/', suffix: '' }, carrier2: { prefix: 'SIP/', suffix: '' },
  predictiveOnPbx: true, sipCarrierRinging: false, telefonicaMode: false,
  maxLines: 240, maxValidation: 0, dialMode: 'Normal', interDialingDelayMs: 300, amdDelayDeliverySeconds: 1,
  maxRingingSeconds: 22, initialOverdialFactor: 0.001, callAgain: false, rateRecords: false,
})

onMounted(async () => {
  if (isNew.value) { form.value = blank(); return }
  try {
    const v = await api(`/api/config/campaigns/${props.id}`)
    form.value = { ...blank(), ...v.config, asteriskSecret: '' }
    meta.value = v
  } catch (e) {
    errors.value = [e.status === 404 ? 'La campaña no existe.' : e.message]
  }
  // Mientras este bloqueada (marcando o con llamadas), revisa cada 2 s para habilitar Guardar en cuanto se pueda.
  poll = setInterval(async () => {
    if (isNew.value || !locked.value) return
    const v = await api(`/api/config/campaigns/${props.id}`).catch(() => null)
    if (v) meta.value = { ...meta.value, running: v.running, idle: v.idle, activeCalls: v.activeCalls }
  }, 2000)
})
let poll
onBeforeUnmount(() => clearInterval(poll))

// ---- Definicion de la pantalla ----
const sections = [
  {
    title: 'Campaña',
    fields: [
      { key: 'id', label: 'Identificador', legacy: '', help: 'Interno, no cambia despues de crear. Minusculas, sin espacios.', onlyNew: true },
      { key: 'displayName', label: 'Nombre visible', legacy: 'título de la ventana' },
      { key: 'predictivoCampaign', label: 'Carpeta en Predictivo', legacy: 'campaign', help: 'Se agrega al final de las URLs. Vacio = el identificador.' },
      { key: 'campaignNumber', label: 'Número de campaña (r2)', legacy: 'campaignNumber' },
      { key: 'center', label: 'Centro de precarga', legacy: 'centroPrecarga', help: 'Ej. SJR2' },
      { key: 'costCenter', label: 'Centro de costo', legacy: 'campaniaCtroCosto', help: 'Lleva guion bajo. Ej. ITS_O_CITI_TDC. Viaja en el CallerID.' },
    ],
  },
  {
    title: 'Servidores de Predictivo',
    fields: [
      { key: 'dialerLinkBaseUrl', label: 'dialer_link', legacy: 'dialerprefix', help: 'Sin la campaña al final: se agrega sola.', wide: true },
      { key: 'click2DialBaseUrl', label: 'click2dial', legacy: 'click2dialprefix', help: 'Sin la campaña al final.', wide: true },
      { key: 'allocateBaseUrl', label: 'allocate_911 (precarga)', legacy: 'precarga_server', help: 'Ej. http://172.43.62.113/allocate_911/', wide: true },
      { key: 'useTomcatPreAvail', label: 'Usar getpre_avail de Tomcat', legacy: 'getpre_avail_java', type: 'bool' },
      { key: 'tomcatBaseUrl', label: 'URL de Tomcat', legacy: 'tomcat_server', wide: true, showIf: (f) => f.useTomcatPreAvail },
    ],
  },
  {
    title: 'Asterisk',
    fields: [
      { key: 'asteriskHost', label: 'IP de Asterisk', legacy: 'asteriskNodeIP', help: 'Ej. 172.43.62.140' },
      { key: 'asteriskNodeId', label: 'Nodo de Asterisk', legacy: 'asterisknodeid', help: 'Ej. 1030' },
      { key: 'asteriskEventsPort', label: 'Puerto de eventos', legacy: '5038', type: 'number' },
      { key: 'asteriskCommandsPort', label: 'Puerto de comandos', legacy: 'puertoProxy', type: 'number' },
      { key: 'asteriskUser', label: 'Usuario AMI', legacy: 'usrPredictivo' },
      { key: 'asteriskSecret', label: 'Contraseña AMI', legacy: 'passwdPredictivo', type: 'password' },
    ],
  },
  {
    title: 'Troncales y gateways',
    fields: [
      { key: 'gatewayInfo', label: 'Gateways SIP (informativo)', legacy: 'gwSIP', help: 'Ej. 62.130 DIR & 62.135 DIR', wide: true },
      { key: 'carrier1.prefix', label: 'Carrier 1: tecnología', legacy: 'cadenaMarcado', help: 'Ej. SIP/' },
      { key: 'carrier1.suffix', label: 'Carrier 1: troncal', legacy: 'cadenaMarcadoTrk', help: 'Ej. @prdctvsfm140to130' },
      { key: 'carrier2.prefix', label: 'Carrier 2: tecnología', legacy: 'cadenaMarcado2' },
      { key: 'carrier2.suffix', label: 'Carrier 2: troncal', legacy: 'cadenaMarcadoTrk2', help: 'Ej. @prdctvsjr2140to135' },
      { key: 'predictiveOnPbx', label: 'Predictivo en PBX (balancea carriers)', legacy: 'predictivoEnPBX', type: 'bool',
        help: 'Apagado: fijos por carrier 1 y celulares por carrier 2.' },
      { key: 'sipCarrierRinging', label: 'Carrier SIP (sin evento de timbrado)', legacy: 'CarrierSIP', type: 'bool' },
      { key: 'telefonicaMode', label: 'Modo Telefónica', legacy: 'campaign = "telefonica"', type: 'bool' },
    ],
  },
  {
    title: 'Marcación',
    fields: [
      { key: 'maxLines', label: 'Máximo de líneas', legacy: 'maxLineas', type: 'number' },
      { key: 'maxValidation', label: 'Líneas reservadas para validación', legacy: 'maxValidacion', type: 'number' },
      { key: 'dialMode', label: 'Modo de marcación', legacy: 'modoMarcacion', type: 'select',
        options: [['Normal', 'Normal'], ['Desfasado', 'Desfasado'], ['Amex', 'Amex (semi-predictivo)']] },
      { key: 'interDialingDelayMs', label: 'Retardo entre llamadas (ms)', legacy: 'interDailingDelay', type: 'number', help: 'Maxcom soporta 600.' },
      { key: 'amdDelayDeliverySeconds', label: 'Retardo de entrega al agente (s)', legacy: 'amdDelayDelivery', type: 'number' },
      { key: 'maxRingingSeconds', label: 'Timbrado inicial (s)', legacy: 'tiempoMaxRinging', type: 'number', help: '19 a 32. Se puede cambiar en vivo.' },
      { key: 'initialOverdialFactor', label: 'Overdial inicial', legacy: 'overdialfactor', type: 'number', step: 'any' },
      { key: 'callAgain', label: 'Remarcar teléfonos (causas 17 y 19)', legacy: 'callagain', type: 'bool' },
      { key: 'rateRecords', label: 'Calificar registros en precarga', legacy: 'RaiteRecords', type: 'bool' },
    ],
  },
]

function get(path) {
  return path.split('.').reduce((o, k) => o?.[k], form.value)
}
function set(path, value) {
  const keys = path.split('.')
  const last = keys.pop()
  keys.reduce((o, k) => o[k], form.value)[last] = value
}

// ---- Vista previa de como queda en Predictivo y en Asterisk ----
const folder = computed(() => (form.value?.predictivoCampaign || form.value?.id || '…').trim())
const join = (base) => (base ? base.replace(/\/+$/, '') + '/' + folder.value + '/' : '')
const preview = computed(() => form.value && [
  ['allocatecall', join(form.value.allocateBaseUrl) + 'allocatecall.php'],
  ['requestcallid', join(form.value.click2DialBaseUrl) + 'requestcallid.php'],
  ['pre_avail', join(form.value.dialerLinkBaseUrl) + 'pre_avail.php'],
  ['Canal carrier 1', `${form.value.carrier1.prefix}014421234567${form.value.carrier1.suffix}`],
  ['Canal carrier 2', `${form.value.carrier2.prefix}0444421234567${form.value.carrier2.suffix}`],
])

const locked = computed(() => !isNew.value && (meta.value.running || meta.value.activeCalls > 0))

async function save() {
  errors.value = []
  saved.value = ''
  busy.value = true
  try {
    const body = JSON.parse(JSON.stringify(form.value)) // los campos numericos ya se guardan como numero
    const v = isNew.value
      ? await api('/api/config/campaigns', { method: 'POST', body })
      : await api(`/api/config/campaigns/${props.id}`, { method: 'PUT', body })
    meta.value = v
    form.value = { ...blank(), ...v.config, asteriskSecret: '' }
    saved.value = 'Parámetros guardados y aplicados.'
    refreshList()
    if (isNew.value) router.replace(`/parametros/${v.config.id}`)
  } catch (e) {
    errors.value = String(e.message).split('\n')
  } finally {
    busy.value = false
  }
}

async function remove() {
  try {
    await api(`/api/config/campaigns/${props.id}`, { method: 'DELETE' })
    router.push('/parametros')
  } catch (e) {
    errors.value = String(e.message).split('\n')
  }
}
</script>

<template>
  <div class="page-head">
    <div>
      <RouterLink to="/parametros" class="small">← Parámetros</RouterLink>
      <h1>{{ isNew ? 'Nueva campaña' : form?.displayName || props.id }}</h1>
    </div>
    <div v-if="canEdit && form" class="inline">
      <ConfirmButton v-if="!isNew" label="Borrar campaña" question="¿Borrar la campaña y sus parámetros?" kind="danger"
                     :disabled="locked || busy" @confirm="remove" />
      <button class="primary" :disabled="locked || busy" @click="save">{{ busy ? 'Guardando…' : isNew ? 'Crear campaña' : 'Guardar' }}</button>
    </div>
  </div>

  <div v-if="!canEdit" class="card small muted" style="margin-bottom: 16px">Solo un administrador puede cambiar parámetros.</div>
  <div v-else-if="locked" class="alert" style="margin-bottom: 16px">
    {{ meta.running ? 'La campaña está marcando.' : `La campaña tiene ${meta.activeCalls} llamadas en curso.` }}
    Detenla y espera a que terminen las llamadas para guardar cambios.
    <RouterLink :to="`/campanias/${props.id}`">Ir a la campaña</RouterLink>
  </div>
  <div v-if="errors.length" class="alert" style="margin-bottom: 16px" role="alert">
    <div v-for="(e, i) in errors" :key="i">{{ e }}</div>
  </div>
  <p v-if="saved" class="status good"><span class="dot"></span>{{ saved }}</p>

  <div v-if="form" class="grid two">
    <div class="grid">
      <fieldset v-for="s in sections" :key="s.title" class="card section" :disabled="!canEdit">
        <h2>{{ s.title }}</h2>
        <div class="fields">
          <template v-for="f in s.fields" :key="f.key">
            <label v-if="(!f.onlyNew || isNew) && (!f.showIf || f.showIf(form))" class="field" :class="{ wide: f.wide, bool: f.type === 'bool' }">
              <span class="label-row">{{ f.label }} <code v-if="f.legacy" class="legacy">{{ f.legacy }}</code></span>
              <span v-if="f.type === 'bool'" class="switch">
                <input type="checkbox" :checked="get(f.key)" @change="set(f.key, $event.target.checked)" />{{ get(f.key) ? 'Sí' : 'No' }}
              </span>
              <select v-else-if="f.type === 'select'" :value="get(f.key)" @change="set(f.key, $event.target.value)">
                <option v-for="[v, t] in f.options" :key="v" :value="v">{{ t }}</option>
              </select>
              <input v-else-if="f.type === 'password'" type="password" autocomplete="new-password" :value="get(f.key)"
                     :placeholder="meta.hasAsteriskSecret ? 'Guardada. Escribe solo para cambiarla' : 'Sin contraseña'"
                     @input="set(f.key, $event.target.value)" />
              <input v-else :type="f.type === 'number' ? 'number' : 'text'" :step="f.step || 1" :value="get(f.key)"
                     spellcheck="false" @input="set(f.key, f.type === 'number' ? Number($event.target.value) : $event.target.value)" />
              <span v-if="f.help" class="help">{{ f.help }}</span>
            </label>
          </template>
        </div>
      </fieldset>
    </div>

    <div>
      <div class="card sticky">
        <h2>Así queda</h2>
        <p class="small muted" style="margin-top: -6px">Se actualiza mientras escribes.</p>
        <dl class="preview">
          <template v-for="[k, v] in preview" :key="k">
            <dt>{{ k }}</dt><dd><code>{{ v }}</code></dd>
          </template>
        </dl>
        <p class="small muted">Los cambios se aplican al guardar. La campaña queda detenida; iníciala desde su pantalla.</p>
      </div>
    </div>
  </div>
</template>

<style scoped>
.section { margin: 0; }
fieldset:disabled { opacity: 0.85; }
.fields { display: grid; grid-template-columns: 1fr 1fr; gap: 14px 18px; }
.field.wide { grid-column: 1 / -1; }
.label-row { display: flex; align-items: baseline; gap: 8px; flex-wrap: wrap; }
.legacy { font-size: 0.75rem; color: var(--text-secondary); background: var(--surface-2); padding: 1px 6px; border-radius: 4px; }
.help { font-size: 0.78rem; color: var(--text-secondary); }
.sticky { position: sticky; top: 72px; }
.preview { display: grid; gap: 4px; margin: 0 0 12px; }
.preview dt { font-size: 0.8rem; color: var(--text-secondary); margin-top: 6px; }
.preview dd { margin: 0; word-break: break-all; font-size: 0.85rem; }
@media (max-width: 700px) { .fields { grid-template-columns: 1fr; } }
</style>
