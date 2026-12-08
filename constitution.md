# Central Management Platform (CMP)
## Especificación Maestra Funcional y Técnica

**Versión:** 0.2.1  
**Estado:** Aprobado - Línea base cerrada para diseño detallado  
**Idioma de la interfaz:** Español  
**Propietario:** Presencia Virtual  
**Tipo de sistema:** Plataforma centralizada de administración comercial, identidad y licenciamiento de productos SaaS.

---

# 1. Visión y objetivos

Central Management Platform (CMP) será la plataforma central desde la cual el propietario administrará los productos de software comercializados por Presencia Virtual.

CMP centralizará:

- Empresas clientes.
- Usuarios e identidad.
- Productos y módulos.
- Suscripciones.
- Licencias.
- Facturas externas y estados de pago.
- Solicitudes de contratación.
- Roles y permisos.
- Integraciones entre productos.
- Auditoría.
- Seguridad y privacidad.
- Operaciones y monitoreo.

CMP no será un sistema contable ni un software de facturación fiscal. Su responsabilidad será administrar la relación comercial, el acceso a los productos y el estado de las licencias.

## 1.1. Principios fundamentales

1. CMP será la fuente central de verdad para identidad, suscripciones y licencias.
2. Los productos podrán desarrollarse en diferentes lenguajes y tecnologías.
3. La integración será independiente del lenguaje de programación.
4. Los clientes compartirán infraestructura como modelo predeterminado.
5. Las instalaciones independientes de productos para clientes especiales no alterarán el modelo único de datos, identidad y auditoría de CMP.
6. La seguridad y la separación de información entre empresas serán obligatorias.
7. Las operaciones comerciales relevantes serán auditables.
8. La arquitectura permitirá evolucionar sin imponer microservicios desde el inicio.

# 2. Alcance funcional

## 2.1. Funcionalidades incluidas

- Administración de empresas.
- Administración de productos y módulos.
- Gestión de usuarios e identidad centralizada.
- Autenticación y MFA.
- Administración de roles y permisos.
- Gestión de invitaciones.
- Suscripciones y períodos comerciales.
- Administración de licencias.
- Registro de facturas externas.
- Registro manual de pagos.
- Suspensión y reactivación por mora.
- Solicitudes de módulos adicionales.
- Integraciones REST y webhooks.
- Auditoría.
- Gestión documental.
- Privacidad y consentimientos.
- Incidentes de seguridad.
- Dashboard administrativo.
- Monitoreo y observabilidad.

## 2.2. Funcionalidades excluidas

CMP no:

- Emite facturas fiscales.
- Calcula IVA ni otros impuestos.
- Gestiona contabilidad.
- Procesa pagos bancarios o tarjetas.
- Administra importes, monedas o métodos de pago.
- Administra versiones de productos.
- Gestiona instalaciones, servidores o endpoints de productos.
- Administra sucursales, departamentos o jerarquías empresariales.
- Proporciona trials gratuitos.

# 3. Arquitectura general

## 3.1. Estilo arquitectónico

Se adopta un **Modular Monolith con procesos independientes**.

Componentes principales:

1. Frontend administrativo.
2. CMP API.
3. CMP Worker.
4. PostgreSQL.
5. Infraestructura de almacenamiento documental.
6. Servicio de gestión de secretos.
7. Infraestructura de observabilidad.
8. Mecanismos de integración externa.

## 3.2. Tecnologías

| Componente | Tecnología |
|---|---|
| Frontend | React + TypeScript |
| API | .NET 10 Web API |
| Worker | .NET 10 Background Worker |
| Base de datos | PostgreSQL |
| Documentos | Almacenamiento de Objetos compatible con S3 (ej. MinIO/S3) abstraído mediante la interfaz DocumentStorage |
| Contratos API | OpenAPI |
| Contratos de eventos | JSON Schema |
| Instrumentación | OpenTelemetry |
| Comunicación | REST + Webhooks HTTP |
| Integración continua | CI/CD |

La arquitectura deberá mantener los módulos de dominio y aplicación independientes de los mecanismos de infraestructura.

## 3.3. Despliegue

- Frontend desplegado independientemente.
- API y Worker como procesos separados.
- PostgreSQL como persistencia central.
- API y Worker compartirán módulos de dominio y aplicación.
- No se dependerá de estado compartido en memoria.
- Se permitirá escalar horizontalmente los componentes que lo requieran.

## 3.4. Monolito modular

La separación inicial de dominios contemplará:

- Companies.
- Identity.
- Authorization.
- Products.
- Modules.
- Subscriptions.
- Billing Documents.
- Licenses.
- Integrations.
- Events.
- Audit.
- Notifications.
- Privacy.
- Documents.
- Security Incidents.
- Administration.

La estructura física y las dependencias entre módulos deberán definirse en las especificaciones de arquitectura.

# 4. Empresas y aislamiento

## 4.1. Modelo de empresas

Cada empresa será una entidad independiente.

Datos registrados:

- CompanyId.
- Razón social.
- Nombre comercial.
- Identificación fiscal.
- País de registro.
- Dirección internacional.
- Teléfono con código de país.
- Email de contacto.
- Estado.
- Fecha de registro.

Se admitirán empresas de cualquier país.

No se administrarán sucursales ni jerarquías empresariales dentro de CMP.

## 4.2. Aislamiento de información

Modelo único de aislamiento:

- Base de datos compartida en PostgreSQL para todos los clientes.
- Tablas compartidas.
- CompanyId como discriminador estricto de aislamiento en todas las tablas multi-tenant.
- PostgreSQL Row-Level Security (RLS) obligatorio como segunda capa de defensa, complementando la discriminación por CompanyId aplicada por la aplicación.

No existirá la opción de base de datos independiente por cliente dentro de CMP, dado que rompería la centralización de Identidad, Auditoría Global y Transactional Outbox.

El backend determinará la empresa desde el contexto autenticado. Nunca confiará en un CompanyId enviado libremente por el frontend.

# 5. Productos y módulos

## 5.1. Productos

Cada producto tendrá un ProductId UUID v7, único e inmutable.

## 5.2. Módulos

Cada producto podrá tener múltiples módulos.

Cada módulo tendrá un ModuleId UUID v7, único e inmutable.

CMP administrará:

- Catálogo.
- Estado comercial.
- Capacidades declaradas.
- Solicitudes de contratación.
- Suscripciones asociadas.
- Licencias.

CMP no administrará versiones técnicas ni compatibilidad de versiones.

## 5.3. Retiro comercial

Al desactivar un producto:

- No se permitirán nuevas contrataciones.
- No se generarán renovaciones futuras.
- Las licencias pagadas existentes permanecerán vigentes hasta su vencimiento.

La misma política se aplicará a los módulos.

La discontinuación comercial no implica apagar automáticamente la infraestructura del producto.

# 6. Identidad y autenticación

## 6.1. Identity centralizado

CMP será responsable de:

- Autenticación.
- Credenciales.
- Sesiones.
- Tokens.
- MFA.
- Recuperación de contraseñas.
- Invitaciones.

Los productos delegarán la autenticación y validarán los tokens emitidos por CMP.

## 6.2. Identidad global y membresías por empresa

No existirán cuentas duplicadas e independientes por empresa.

El modelo de identidad se separará en dos conceptos:

**Principal de Identidad Global (UserId):**

- UserId será UUID v7, único en toda la plataforma.
- Concentrará credenciales, sesiones base y MFA.
- La **inscripción de factores MFA** (TOTP, WebAuthn/Passkeys, correo electrónico verificado) pertenecerá al Principal de Identidad Global.
- El correo electrónico será único a nivel de plataforma e identificará al principal de identidad.

**Membresía por Empresa (CompanyMembership):**

- Vinculará al usuario con cada empresa a la que pertenece.
- Definirá los roles y permisos específicos del usuario dentro de cada empresa.
- Un usuario podrá tener membresías en múltiples empresas.

Un usuario con el mismo correo podrá acceder a múltiples empresas con una única identidad, seleccionando el contexto de empresa (CompanyId) al iniciar sesión o al emitir el token. El token incluirá el CompanyId del contexto seleccionado y los roles derivados de la CompanyMembership correspondiente.

La **política de exigencia de MFA (enforcement / step-up)** se evaluará al seleccionar el contexto (CompanyId + Rol, o CMP Admin), no durante la inscripción de factores. Si un contexto exige MFA y el usuario no tiene un factor compatible enrolado, el sistema le exigirá configurarlo antes de emitir el token de contexto.

## 6.3. JWT y continuidad

Los productos validarán localmente:

- Firma.
- Issuer.
- Audience.
- Expiración.

Los refresh tokens serán administrados por CMP.

La **sesión base y el Refresh Token pertenecerán al Principal de Identidad Global (UserId)**, mientras que los **Access Tokens (5 a 15 minutos) serán contextuales** (CompanyId + Role).

El cambio entre empresas activas dentro de una misma sesión se realizará mediante un **intercambio explícito de contexto**, que emitirá un nuevo Access Token contextual validando que la CompanyMembership y la empresa sigan activas. No será necesario reingresar credenciales, salvo que la empresa destino exija un nivel de MFA superior aún no satisfecho en la sesión.

Ante indisponibilidad de CMP Identity:

- Las sesiones existentes podrán continuar con access tokens válidos.
- No habrá nuevos logins que requieran CMP.
- No habrá renovaciones que requieran CMP.
- Las revocaciones podrán tardar en propagarse.

## 6.4. MFA

Para empresas:

- Configurable por empresa y rol.
- Códigos de un solo uso enviados por correo.
- Expiración corta.
- Límites de intentos y solicitudes.
- Invalidación del código anterior.
- Auditoría.

Para CMP Admin:

- MFA obligatorio.
- Métodos permitidos: TOTP (aplicación autenticadora) o WebAuthn/Passkeys.
- El código por correo electrónico no será aceptado como método MFA para CMP Admin.

Para usuarios de empresas cliente:

- El código por correo electrónico podrá habilitarse como método MFA configurable por empresa y rol.

## 6.5. Recuperación de contraseñas

- Recuperación autónoma mediante enlace seguro por correo.
- Asistencia administrativa excepcional.
- Company Administrator no conocerá ni establecerá contraseñas.

## 6.6. Sesiones

Se permitirán múltiples sesiones simultáneas.

Cada sesión pertenecerá al Principal de Identidad Global y podrá abarcar múltiples contextos de empresa mediante intercambio de contexto (Sección 6.3).

Los usuarios podrán:

- Consultar sesiones activas.
- Cerrar una sesión.
- Cerrar las demás sesiones.

CMP Admin podrá revocar sesiones.

La desactivación de una cuenta revocará sus sesiones.

## 6.7. Administradores globales

CMP permitirá múltiples cuentas administrativas.

Existirán roles administrativos diferenciados.

Solamente un CMP Admin con permisos de acceso completo podrá crear nuevas cuentas CMP Admin.

Todas las cuentas CMP Admin tendrán MFA obligatorio.

Se implementará una cuenta de emergencia break-glass:

- Independiente de las cuentas habituales.
- Con credenciales protegidas.
- Uso excepcional.
- Auditoría obligatoria.
- Alertas de utilización.
- Revisión posterior.
- Rotación de credenciales.

## 6.8. Roles administrativos especializados

Existirá el rol Privacy Administrator.

Tendrá permisos específicos para gestionar privacidad, consentimientos y solicitudes de titulares, sin acceso administrativo global.

# 7. Usuarios y autorización

## 7.1. Invitaciones

Company Administrator podrá invitar usuarios mediante correo electrónico.

Si el correo invitado ya corresponde a un Principal de Identidad Global existente, la invitación creará una nueva CompanyMembership para esa identidad, sin duplicar la cuenta ni requerir nuevas credenciales.

Las invitaciones:

- Serán de un solo uso.
- Tendrán vencimiento.
- Permitirán establecer credenciales únicamente cuando no exista identidad global previa.
- Podrán cancelarse.

## 7.2. Límite de usuarios

El límite será global por empresa.

Un usuario que acceda a varios productos de la misma empresa contará una sola vez.

Las invitaciones pendientes y vigentes ocuparán una plaza.

Las invitaciones vencidas o canceladas no contarán.

## 7.3. Exceso de usuarios

Se permitirá exceder temporalmente el límite.

Período de tolerancia: 15 días.

Después:

- Se bloquearán nuevas altas e invitaciones mientras el conteo activo más las invitaciones vigentes sea igual o superior al límite contratado.
- Los usuarios existentes podrán continuar trabajando.

La política no suspenderá accesos ni licencias.

## 7.4. Roles y permisos

CMP ofrecerá roles estándar y permitirá roles personalizados.

Ejemplos:

- Company Administrator.
- Manager.
- Operator.
- Viewer.

Cada producto declarará sus capacidades.

CMP Admin administrará el catálogo de permisos y capacidades disponibles.

Company Administrator podrá crear roles personalizados utilizando únicamente permisos habilitados para su empresa y plan.

Los permisos efectivos nunca superarán las capacidades contratadas.

## 7.5. Asignación de permisos

Se utilizará:

- Un rol principal por producto.
- Permisos individuales adicionales.

Los permisos adicionales podrán ser permanentes o temporales.

Los permisos temporales tendrán vencimiento y deberán comprobarse localmente.

Resolución de conflictos entre permisos:

- Principio Deny-overrides: la denegación explícita prevalecerá siempre sobre cualquier concesión.
- Los permisos efectivos estarán delimitados siempre por el techo de capacidades del plan contratado.

# 8. Suscripciones y licencias

## 8.1. Suscripciones

Las suscripciones serán mensuales.

Cada módulo tendrá su propio ciclo y aniversario.

Cada suscripción definirá explícitamente su **período de cobertura**, con fecha de inicio y fecha de fin, que deberá coincidir con los períodos de cobertura registrados en las facturas asociadas.

El pago de un módulo no condicionará la renovación de otros módulos, salvo la política global de mora.

## 8.2. Licencias

Toda licencia requerirá:

- Contratación.
- Período definido.
- Factura asociada.
- Confirmación de pago.

No existirán pruebas gratuitas.

## 8.3. Renovaciones

CMP generará automáticamente las facturas de renovación con antelación, de forma predeterminada 15 días antes del vencimiento del período vigente.

Tras el vencimiento del período sin pago, existirá un **período de gracia configurable** durante el cual el módulo permanecerá accesible.

Al finalizar el período de gracia sin pago:

- La licencia no se extenderá más allá del período pagado.
- El módulo se cortará (expirará) al finalizar el período de gracia.

Si durante el período de gracia o con posterioridad se registra el pago, la renovación se activará y la cobertura se extenderá según corresponda.

Adicionalmente, alcanzar dos o más facturas vencidas e impagas disparará la suspensión global de la empresa conforme a la política de mora (Sección 10.2).

## 8.4. Cancelaciones

Solamente CMP Admin podrá cancelar suscripciones.

La cancelación:

- Impedirá futuras renovaciones.
- Mantendrá la licencia activa hasta finalizar el período pagado.
- Marcará posteriormente la suscripción como Expired.

Una nueva contratación creará una nueva suscripción.

## 8.5. Módulos adicionales

Company Administrator podrá solicitar módulos desde el producto.

Flujo:

1. El producto envía la solicitud a CMP.
2. CMP Admin revisa.
3. CMP Admin aprueba o rechaza.
4. Si se aprueba, se registra la contratación.
5. Se registra la factura externa.
6. CMP Admin confirma el pago.
7. Se activa la licencia.

La nueva contratación comenzará en la fecha de confirmación del pago y finalizará en el próximo aniversario correspondiente.

Estados de solicitud:

- Pending.
- Approved.
- Rejected.
- Cancelled.

El rechazo requiere motivo, actor y fecha.

Una solicitud aprobada no activa por sí misma una licencia.

# 9. Facturas y pagos

## 9.1. Alcance

CMP no emitirá facturas ni gestionará importes monetarios.

Toda la parte monetaria será administrada externamente.

CMP registrará únicamente:

- Documento externo.
- Empresa.
- Fecha de emisión.
- Fecha de vencimiento.
- Fecha de pago.
- Estado.
- Suscripciones, módulos o conceptos asociados.

Para cada suscripción, módulo o concepto asociado, CMP registrará además:

- **Fecha de inicio de cobertura.**
- **Fecha de fin de cobertura.**

Estos períodos de cobertura permitirán validar qué períodos quedan descubiertos al anular una factura (Sección 9.4) y sustentarán el cálculo del estado comercial y de la mora.

Estados:

- Pending.
- Paid.
- Anulada.

## 9.2. Asociación de facturas

Una factura podrá asociarse a varias suscripciones, módulos o conceptos.

Un módulo podrá aparecer en diferentes facturas a lo largo del tiempo.

La factura no activará licencias por sí misma.

## 9.3. Registro de pago

Solamente CMP Admin podrá marcar una factura como Pagada.

Se registrará la fecha efectiva del pago.

No se gestionarán:

- Pagos parciales.
- Saldos.
- Métodos de pago.
- Monedas.
- Importes.

## 9.4. Corrección y anulación

Una factura registrada no podrá editarse.

Para corregirla:

- Se anulará el registro.
- Se indicará motivo.
- Se conservará el original.
- Se creará un nuevo registro.
- Se establecerá relación entre original y reemplazo.

La anulación de una factura pagada estará permitida mediante confirmación administrativa especial.

Anular no significa reembolsar.

Al anular una factura, CMP validará los períodos de cobertura registrados para cada concepto asociado y determinará qué períodos quedan descubiertos.

Las licencias asociadas se suspenderán inmediatamente si no existe otra factura válida que cubra sus períodos de cobertura.

# 10. Mora y suspensión

## 10.1. Estados comerciales

CMP calculará automáticamente el estado comercial.

Estados:

- Al día.
- Pendiente.
- En mora.
- Sin actividad.

La prioridad será:

En mora > Pendiente > Al día.

## 10.2. Política de mora

Una factura vencida e impaga:

- Mantiene accesos y licencias durante el período de gracia configurable definido en la Sección 8.3.

Dos o más facturas vencidas e impagas:

- Suspensión inmediata de toda la empresa.
- Bloqueo de todos los accesos.
- Suspensión de todas las licencias.

La suspensión será a nivel Company, no por módulo.

Las facturas de renovación se generarán con antelación (15 días antes del vencimiento del período) para dar margen al pago antes del vencimiento y del período de gracia.

## 10.3. Reactivación

Al regularizar la deuda:

- Se reactiva automáticamente la empresa.
- Se reactivan accesos y licencias que sigan dentro de períodos pagados.
- No se extienden períodos vencidos sin pago.

## 10.4. Baja de empresa

La baja será lógica.

Estado: Deactivated.

Consecuencias:

- Bloqueo de accesos.
- Revocación de sesiones.
- Suspensión de licencias.
- Conservación de historial y documentos.
- Prohibición de nuevas contrataciones.

Una empresa desactivada requerirá intervención administrativa explícita para volver a activarse.

La suspensión por mora y la desactivación administrativa serán estados distintos.

# 11. Integración con productos

## 11.1. API

CMP expondrá una API REST centralizada:

`/api/v1/`

Características:

- HTTPS.
- OpenAPI.
- Contratos agnósticos del lenguaje.
- Versionado por URL.
- Múltiples versiones simultáneas durante períodos de transición.

Los cambios incompatibles requerirán una nueva versión.

## 11.2. Autenticación de integraciones

Se contemplarán:

- ClientId.
- ClientSecret.
- Tokens de usuario.

Las operaciones podrán requerir identidad M2M y contexto de usuario simultáneamente.

Los secretos M2M:

- Se generarán una sola vez.
- Se mostrarán una sola vez.
- Se almacenarán mediante hash seguro.
- Podrán rotarse y revocarse.
- Tendrán permisos independientes.

Cada producto podrá tener múltiples credenciales.

## 11.3. Capacidades

Los productos declararán sus capacidades.

CMP Admin aprobará o rechazará cada capacidad.

Las credenciales solamente podrán utilizar capacidades aprobadas.

Los cambios compatibles no requerirán nueva aprobación.

Los cambios incompatibles sí.

## 11.4. Eventos

Se adoptará un modelo híbrido:

- REST para operaciones y consultas inmediatas.
- Webhooks HTTP para notificaciones de cambios.
- Consultas periódicas para recuperación y sincronización.

Los eventos tendrán una estructura común:

- eventId.
- eventType.
- occurredAt.
- companyId.
- productId.
- schemaVersion.
- correlationId.
- payload.

Los eventos se documentarán mediante JSON Schema.

Ejemplos:

- UserDeactivated.
- UserRoleChanged.
- LicenseActivated.
- LicenseSuspended.
- SubscriptionRenewed.
- CompanySuspended.
- ProductModuleChanged.

## 11.5. Outbox

Se utilizará PostgreSQL Transactional Outbox.

Un Worker independiente procesará los eventos.

La solución incluirá:

- Reintentos.
- Confirmación de entrega.
- Dead Letter.
- Idempotencia.
- Registro de fallos.
- Reprocesamiento manual.

La infraestructura podrá evolucionar posteriormente a RabbitMQ sin modificar los contratos de eventos.

## 11.6. Seguridad de webhooks

Firma HMAC-SHA256.

Se incluirán:

- Timestamp.
- EventId.
- KeyId.
- SchemaVersion.

Los consumidores verificarán firma, timestamp e idempotencia.

Los secretos serán independientes por producto y endpoint.

## 11.7. Indisponibilidad de CMP

Los productos conservarán información local persistente sobre:

- Identidad.
- Permisos.
- Licencias.
- Módulos.
- Estado de suscripción.
- Expiración.
- Última sincronización.
- Versión de información.

Las licencias utilizarán Signed License Leases con tolerancia de 72 horas.

Los access tokens tendrán corta duración, entre 5 y 15 minutos, para limitar la ventana de exposición ante compromisos o revocaciones.

Los productos continuarán utilizando la última información válida disponible durante interrupciones de CMP, respetando las expiraciones.

No se permitirán nuevas activaciones ni renovaciones durante la interrupción.

## 11.8. Sincronización

La recuperación será automática.

Se utilizarán:

- Eventos pendientes.
- Consultas de estado.
- Reintentos.
- Idempotencia.
- Recuperación mediante API.

Adicionalmente, CMP implementará un mecanismo de **Push Revocation** mediante webhooks de alta prioridad para notificar revocaciones críticas (suspensiones, revocaciones de licencias o sesiones) con la menor latencia posible, sin depender de la expiración natural de los tokens.

Para detectar desincronizaciones (drift) entre los productos y CMP sin transferir cargas completas, CMP expondrá un endpoint ligero de **Sync Digest / Hash de estado por empresa**, que permitirá a cada producto comparar el hash de su estado local contra el estado autoritativo y disparar una resincronización completa solo cuando exista divergencia.

Las cachés locales estarán cifradas.

Las claves se protegerán fuera de los datos cifrados.

# 12. Documentación e integración de desarrolladores

Se implementará un portal técnico central inicialmente como documentación Markdown dentro del monorepo, sin portal independiente.

Contendrá:

- OpenAPI.
- JSON Schema.
- Autenticación.
- Webhooks.
- Licencias.
- Sincronización.
- Ejemplos de integración.
- Catálogo de capacidades.

Inicialmente se publicarán contratos agnósticos del lenguaje.

Los SDK oficiales se incorporarán progresivamente cuando exista necesidad.

# 13. Gestión documental

## 13.1. Almacenamiento

Desde el inicio se utilizará **Almacenamiento de Objetos compatible con S3** (ej. MinIO/S3), abstraído mediante una interfaz `DocumentStorage`.

En PostgreSQL se almacenarán únicamente los metadatos del documento, incluyendo el hash SHA-256 de integridad. El contenido binario nunca se almacenará en PostgreSQL (no se utilizará BYTEA).

Los metadatos incluirán:

- Nombre.
- Extensión.
- MIME.
- Tamaño.
- SHA-256.
- CompanyId.
- Estado.

## 13.2. Formatos y límites

Formato inicial permitido: PDF exclusivamente.

Tamaño máximo: 10 MB por archivo.

Se validarán extensión, MIME y estructura real del documento.

Se realizarán controles de seguridad antes de permitir su consulta.

## 13.3. Visualización

CMP tendrá un visualizador PDF integrado.

Permitirá:

- Consultar documentos.
- Navegar páginas.
- Aplicar zoom.
- Descargar originales.

Las consultas y descargas relevantes quedarán registradas en auditoría.

## 13.4. Búsqueda

Búsqueda inicial por:

- Cliente.
- Tipo de documento.
- Fecha.
- Estado.

No se implementará búsqueda por contenido del PDF.

## 13.5. Notificaciones

Las operaciones documentales no generarán notificaciones automáticas.

Quedarán registradas en auditoría.

## 13.6. Conservación

Facturas originales:

- Conservación permanente.
- Inmutabilidad.
- SHA-256 para integridad.

Otros documentos:

- Retención según categoría.
- Conservación de evidencias de incidentes y consentimientos según obligaciones aplicables.
- Eliminación sujeta a autorización y auditoría.

Se utilizará archivo lógico permanente.

La eliminación física requerirá autorización administrativa especial.

# 14. Auditoría

Se adoptará auditoría completa por defecto.

Categorías:

- Identidad.
- Usuarios.
- Autorización.
- Comercial.
- Facturación.
- Licencias.
- Seguridad.
- Sistema.

Cada registro incluirá:

- Timestamp.
- Actor humano o proceso.
- CompanyId cuando corresponda.
- Operación.
- Entidad.
- Identificador.
- Before/After cuando corresponda.
- Origen.
- CorrelationId.

Los registros serán append-only en operaciones normales.

Los registros de auditoría incorporarán **encadenamiento criptográfico de hashes**: cada registro incluirá el hash del registro anterior, de modo que cualquier alteración indebida en el historial append-only sea detectable mediante validación de la cadena.

Los registros de auditoría **no almacenarán PII directa** (nombres, correos o teléfonos en claro dentro de los payloads Before/After). Las personas serán referenciadas mediante su identificador técnico (UserId UUID v7). Los datos personales identificables residirán en las tablas de identidad/perfil, cifrados mediante claves individuales o desacopladas (**Crypto-Shredding / Anonimización por referencia**), permitiendo cumplir las solicitudes de eliminación o anonimización (Sección 16) sin modificar ni romper jamás el encadenamiento criptográfico de hashes del historial append-only.

No se almacenarán passwords ni tokens.

Los cambios de configuración de auditoría también serán auditados.

La retención será configurable por categoría.

Solamente CMP Admin podrá consultar la auditoría global.

El acceso al módulo también será auditado.

# 15. Notificaciones y dashboard

## 15.1. Notificaciones

CMP tendrá notificaciones internas y por correo para CMP Admin.

Los **Company Administrators recibirán notificaciones transaccionales críticas** por correo electrónico, incluyendo:

- Invitaciones de usuarios.
- Avisos de facturas próximas a vencer y vencidas.
- Suspensión inminente o ejecutada por mora.
- Alertas de exceso de cupo de usuarios.

Estas notificaciones transaccionales críticas serán **obligatorias y no desactivables**.

La configuración de preferencias por tipo y canal aplicará exclusivamente a las notificaciones operativas de los CMP Admin internos.

Ejemplos:

- Facturas vencidas.
- Mora.
- Suspensión.
- Reactivación.
- Exceso de usuarios.
- Renovaciones.
- Errores de importación.
- Fallos de distribución de eventos.

Los productos podrán implementar sus propias notificaciones funcionales.

## 15.2. Dashboard

El dashboard será integral, comercial y operativo.

No incluirá importes, ingresos, saldos ni métricas financieras.

Métricas:

- Clientes activos y suspendidos.
- Facturas registradas, pendientes y vencidas.
- Suscripciones.
- Licencias.
- Módulos.
- Usuarios.
- Exceso de usuarios.
- Integraciones.
- Distribución de eventos.
- Estado del Worker.

# 16. Privacidad y protección de datos

CMP implementará un programa integral de privacidad.

Principios:

- Minimización de datos.
- Finalidad definida.
- Consentimiento cuando corresponda.
- Derechos de los titulares.
- Rectificación.
- Acceso.
- Eliminación cuando corresponda.
- Anonimización.
- Retención.
- Trazabilidad.

## 16.1. Solicitudes

Existirá un mecanismo de autoservicio para usuarios.

Company Administrator podrá gestionar solicitudes limitadas a su empresa.

CMP Admin tendrá capacidad global de supervisión y resolución.

Las solicitudes tendrán estados, responsables, fechas e historial.

## 16.2. Consentimientos

Se mantendrá un registro completo:

- Usuario.
- Finalidad.
- Tipo.
- Versión exacta del texto.
- Fecha y hora.
- Origen.
- Estado.
- Fecha de revocación.
- Evidencia.
- Historial.

La revocación no eliminará la evidencia histórica.

Las solicitudes de eliminación o anonimización se cumplirán conforme al mecanismo de Crypto-Shredding / Anonimización por referencia definido en la Sección 14, sin modificar ni romper el encadenamiento criptográfico de hashes de la auditoría.

También se registrará la base jurídica aplicable cuando el tratamiento no dependa del consentimiento.

## 16.3. Privacy Administrator

Rol especializado con permisos específicos.

No tendrá acceso administrativo global.

Sus operaciones quedarán auditadas.

# 17. Seguridad

## 17.1. Clasificación de información

Cuatro niveles:

1. Pública.
2. Interna.
3. Confidencial.
4. Restringida.

Las credenciales y secretos pertenecerán a la categoría restringida.

Los datos restringidos nunca aparecerán en logs.

## 17.2. Secretos

Desarrollo:

- Variables de entorno.
- Archivos secretos protegidos.
- Credenciales independientes.

Producción:

- Gestor centralizado de secretos.
- Control de acceso por componente.
- Rotación.
- Revocación.
- Auditoría.

## 17.3. Cifrado

- HTTPS/TLS en tránsito.
- Cifrado de discos.
- Cifrado de respaldos.
- Cifrado adicional de campos sensibles cuando corresponda.
- Claves independientes.
- Gestión centralizada.
- Rotación y revocación.

Las contraseñas se almacenarán mediante hashing seguro, no cifrado reversible.

## 17.4. Protección de API

- Autenticación y autorización.
- Rate limiting.
- WAF.
- Protección contra OWASP Top 10.
- Protección DDoS.
- Detección de anomalías.
- Alertas.
- Respuesta automatizada ante amenazas.

Las respuestas automáticas deberán limitar el impacto y evitar suspensiones indiscriminadas de clientes.

# 18. Incidentes de seguridad

Se implementará un sistema integral de gestión de incidentes.

Estados:

- Detectado.
- En investigación.
- En mitigación.
- Resuelto.
- Cerrado.

Cada incidente incluirá:

- Severidad.
- Responsable.
- Cronología.
- Acciones.
- Evidencias.
- Seguimiento.
- Historial.

Los incidentes se diferenciarán de errores operativos de integración.

## 18.1. Retención

- Logs de seguridad: 90 días.
- Incidentes: conservación permanente.
- Evidencias asociadas: conservación conforme a su naturaleza y obligaciones aplicables.

La política de auditoría mantiene su configuración independiente.

# 19. Infraestructura y continuidad

## 19.1. Alta disponibilidad

Se adopta alta disponibilidad mediante redundancia de componentes críticos y recuperación automática.

Componentes:

- API redundante.
- PostgreSQL con alta disponibilidad.
- Worker recuperable.
- Balanceo de carga.
- Health checks.
- Monitoreo.
- Failover.

No se requiere infraestructura distribuida geográficamente inicialmente.

## 19.2. Backups

Estrategia completa:

- Respaldos frecuentes.
- Respaldos diarios.
- Respaldos semanales.
- Retención configurable.
- PITR.
- Pruebas periódicas de restauración.
- Cifrado.
- Almacenamiento fuera del servidor principal.

## 19.3. Observabilidad

OpenTelemetry será el estándar de instrumentación.

Se contemplarán:

- Métricas.
- Logs centralizados.
- Trazas distribuidas.
- Alertas.
- Dashboards.
- Correlación mediante CorrelationId.

## 19.4. Gestión de errores

Las integraciones tendrán:

- Reintentos automáticos.
- Registro de intentos.
- Dead Letter.
- Panel de seguimiento.
- Reprocesamiento manual.
- Idempotencia.

No se reintentarán indefinidamente errores permanentes.

## 19.5. Almacenamiento

Existirán cuotas configurables para documentos, logs y otros datos operativos.

Habrá alertas de capacidad.

Las cuotas no podrán provocar eliminación automática de facturas originales ni información comercial de conservación permanente.

# 20. Entornos y despliegue

## 20.1. Entornos

Se utilizarán tres entornos independientes:

- Desarrollo (Development).
- Pre-producción / Validación (Staging).
- Producción (Production).

Cada uno tendrá:

- Base de datos independiente.
- Credenciales independientes.
- Secretos independientes.
- Configuración independiente.

No se utilizarán datos reales de clientes en Desarrollo sin anonimización y autorización.

Toda migración de base de datos y suite de pruebas de integración deberá validarse en Staging antes de promover a Producción. No se permitirá promover cambios a Producción sin validación previa en Staging.

## 20.2. CI/CD

Se adoptará CI/CD con:

- Compilación.
- Pruebas automatizadas.
- Despliegue automático en Desarrollo.
- Despliegue en Staging con validación de migraciones y pruebas de integración.
- Aprobación obligatoria para Producción.
- Despliegue gradual.
- Health checks.
- Rollback automático ante fallos definidos.

Las migraciones de base de datos deberán permitir despliegues compatibles con versiones anteriores.

# 21. Código fuente y metodología

## 21.1. Repositorio

Monorepo privado.

Código propietario.

Contendrá:

- Frontend.
- API.
- Worker.
- Contratos.
- Documentación.
- Pruebas.

Se mantendrán límites modulares claros para permitir una futura separación.

## 21.2. Git

Se utilizará GitHub Flow:

- main protegida.
- Ramas cortas por funcionalidad.
- Pull Requests.
- Revisión.
- Pruebas automáticas.

## 21.3. Documentación

Documentación Markdown dentro del monorepo.

Incluye:

- Arquitectura.
- ADR.
- Reglas de negocio.
- Modelo de datos.
- API.
- Eventos.
- Seguridad.
- Integraciones.
- Despliegue.
- Operación.

## 21.4. Specification-Driven Development

Cada funcionalidad se desarrollará siguiendo:

1. Requisitos.
2. Contratos.
3. Criterios de aceptación.
4. Escenarios de prueba.
5. Implementación.
6. Validación.
7. Actualización documental.

Existirá una especificación general y documentos independientes por módulo.

Los cambios menores podrán aprobarse mediante Pull Request.

Los cambios arquitectónicos, de seguridad y reglas de negocio requerirán aprobación explícita del propietario.

Los contratos de API y eventos deberán evaluar compatibilidad.

# 22. Pruebas y calidad

## 22.1. Pruebas obligatorias

- Unitarias.
- Integración.

Se ejecutarán automáticamente en CI/CD.

## 22.2. Cobertura

- Dominio: mínimo 80%.
- Aplicación: mínimo 80%.
- Infraestructura: sin umbral obligatorio.
- Presentación: sin umbral obligatorio.

## 22.3. Calidad de código

Controles automáticos:

- Formateo.
- Análisis estático.
- Vulnerabilidades.
- Dependencias.
- Licencias.
- Complejidad.
- Duplicación.
- Deuda técnica.

Los problemas críticos deberán impedir la integración o despliegue según su severidad.

# 23. Configuración regional

## 23.1. Idioma

Interfaz exclusivamente en español.

No se implementará internacionalización inicialmente.

## 23.2. Datos

Se admitirán todos los idiomas y caracteres Unicode.

PostgreSQL utilizará UTF-8.

## 23.3. Fechas

Formato de presentación:

DD/MM/YYYY.

## 23.4. Números

Formato:

1.234,56.

## 23.5. Horario

Todos los eventos y registros técnicos se persistirán estrictamente en **UTC**, utilizando el tipo `timestamptz` de PostgreSQL.

Se definirá una **Zona Horaria Comercial Oficial** configurable a nivel de plataforma, que regirá los cortes administrativos y de facturación (vencimientos, períodos de gracia, generación de renovaciones y cálculo de mora).

El frontend convertirá y presentará los timestamps en la zona horaria correspondiente para su visualización.

No habrá configuración de zona horaria por empresa ni usuario.

## 23.6. Exportaciones

Formatos admitidos:

- CSV.
- XLSX.
- PDF.
- JSON.

Las exportaciones respetarán los permisos de acceso y quedarán auditadas.

# 24. Decisiones técnicas y reglas transversales

## 24.1. Identificadores

UUID v7 para identificadores internos y públicos.

No serán reutilizados.

Conocer un UUID no otorga autorización.

## 24.2. Compatibilidad

API y eventos admitirán múltiples versiones durante períodos de transición.

## 24.3. Estructura de clientes

Una Company representa una empresa única.

La estructura interna de sucursales y departamentos corresponderá a los productos.

## 24.4. Instalaciones

CMP no registrará ni administrará instalaciones, entornos, servidores ni endpoints.

Cada producto será responsable de su infraestructura.

# 25. Decisiones pendientes de definición

Las siguientes cuestiones necesitan especificación adicional. No deben considerarse decisiones aprobadas.

## 25.1. Arquitectura y persistencia

- Estructura detallada de módulos y dependencias.
- Esquema relacional completo.
- Estrategia de migraciones.
- Índices y restricciones.
- Estrategia de conexiones PostgreSQL.
- Implementación concreta de alta disponibilidad.
- Tecnología de balanceo y WAF.
- Proveedor de almacenamiento externo de respaldos.
- Tecnología de gestión centralizada de secretos y claves.

## 25.2. Identidad y seguridad

- Duración de refresh tokens (los access tokens quedan definidos en 5 a 15 minutos).
- Política exacta de expiración de sesiones.
- Duración de códigos MFA.
- Política de recuperación de la cuenta break-glass.
- Algoritmo y parámetros de hashing de contraseñas.
- Estrategia de rotación de claves JWT.
- Política de revocación anticipada de tokens.

## 25.3. Licencias y comercialización

- Modelo exacto de Signed License Lease.
- Frecuencia de renovación y sincronización.
- Definición exacta de períodos y límites temporales (duración del período de gracia, antelación de generación de renovaciones).
- Reglas detalladas de cálculo del estado comercial.

## 25.4. Eventos e integraciones

- Contratos completos de cada evento.
- Política de reintentos.
- Tiempo de espera de webhooks.
- Condiciones de ACK.
- Política de Dead Letter.
- Frecuencia de sincronización periódica.
- Política de compatibilidad y retiro de versiones.

## 25.5. Privacidad y conservación

- Plazos concretos por categoría documental.
- Bases jurídicas por finalidad y jurisdicción.
- Procedimiento de anonimización.
- Procedimiento de eliminación física.
- Plazos de atención de solicitudes de titulares.
- Tratamiento de datos incluidos en respaldos.

## 25.6. Operación

- Objetivos de disponibilidad.
- RPO y RTO.
- Frecuencia exacta de respaldos.
- Retención de respaldos.
- Umbrales de alertas.
- Cuotas iniciales de almacenamiento.
- Umbrales de rate limiting.
- Política de respuesta automática ante amenazas.

# 26. Próxima etapa

Antes de implementar CMP, se deberá completar el diseño detallado mediante especificaciones independientes.

Orden de trabajo propuesto:

1. Arquitectura general y estructura del monorepo.
2. Modelo de datos y relaciones.
3. Companies y aislamiento.
4. Identity y autenticación.
5. Roles y autorización.
6. Productos y módulos.
7. Suscripciones y licencias.
8. Facturas y mora.
9. API e integraciones.
10. Eventos y sincronización.
11. Auditoría.
12. Documentos.
13. Privacidad.
14. Seguridad e incidentes.
15. Operación e infraestructura.
16. Frontend administrativo.
17. Estrategia de pruebas y despliegue.

**Criterio de inicio de implementación:** no comenzar a desarrollar un módulo hasta que su especificación, contratos, reglas de negocio, criterios de aceptación y pruebas hayan sido revisados y aprobados.

---

**Fin de la Especificación Maestra CMP v0.2.1**