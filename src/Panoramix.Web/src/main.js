import { createApp } from 'vue'
import { createRouter, createWebHistory } from 'vue-router'
import App from './App.vue'
import { session, loadSession } from './api.js'
import LoginView from './views/LoginView.vue'
import CampaignsView from './views/CampaignsView.vue'
import CampaignView from './views/CampaignView.vue'
import UsersView from './views/UsersView.vue'
import AuditView from './views/AuditView.vue'
import AccountView from './views/AccountView.vue'
import ConfigListView from './views/ConfigListView.vue'
import ConfigEditView from './views/ConfigEditView.vue'
import './styles.css'

const router = createRouter({
  history: createWebHistory(),
  routes: [
    { path: '/login', component: LoginView, meta: { public: true } },
    { path: '/', component: CampaignsView },
    { path: '/campanias/:id', component: CampaignView, props: true },
    { path: '/bitacora', component: AuditView, meta: { control: true } },
    { path: '/usuarios', component: UsersView, meta: { admin: true } },
    { path: '/cuenta', component: AccountView },
    { path: '/parametros', component: ConfigListView, meta: { control: true } },
    { path: '/parametros/nueva', component: ConfigEditView, meta: { admin: true } },
    { path: '/parametros/:id', component: ConfigEditView, props: true, meta: { control: true } },
    { path: '/:rest(.*)*', redirect: '/' },
  ],
})

router.beforeEach(async (to) => {
  if (!session.checked) await loadSession()
  if (to.meta.public) return session.user ? '/' : true
  if (!session.user) return { path: '/login', query: { next: to.fullPath } }
  if (to.meta.admin && !session.user.canAdmin) return '/'
  if (to.meta.control && !session.user.canControl) return '/'
  return true
})

createApp(App).use(router).mount('#app')
