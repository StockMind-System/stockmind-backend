# StockMind Backend

## Alta de productos comprensible

`GET /api/productos/categorias`, con permiso de consulta de productos, devuelve
los nombres, identificadores y descripciones del catálogo persistido. El formulario
presenta nombres para seleccionar, y la API rechaza una categoría inexistente al
crear un producto. Los códigos internos no deben escribirse manualmente.

El alta se divide en identificación, precio/existencias y reposición. Precio,
plazo y costos se ingresan expresamente; no se rellenan importes de ejemplo.
El responsable de compras o administración aporta los costos. Las ayudas explican
cuándo completarlos, ejemplos de cálculo y el significado del nivel de servicio.
Los productos existentes conservan su configuración. Estos cambios requieren
reiniciar la API para habilitar la consulta nueva de categorías.

## Consultas de historial para el cliente

`GET /api/ventas`, `/api/inventario` y `/api/compras` aceptan los parámetros
opcionales `productId`, `search`, `from`, `to` y `state`, además de `page` y
`pageSize`. Texto busca por nombre/código de producto y por referencia de venta,
motivo del movimiento o proveedor/documento, según el módulo. Los términos se
escapan antes de usarse en expresiones de búsqueda.

`from` y `to` usan `yyyy-MM-dd` e incluyen ambos días completos en Perú (UTC-5).
La consulta MongoDB emplea límite inferior inclusivo y superior exclusivo. Los
filtros y el conteo se aplican antes de la paginación. Se rechazan rangos invertidos,
textos de más de 100 caracteres y estados ajenos al módulo. `state` permite
`Pending/Approved/Received/Rejected` en compras y `Entrada/Salida/Ajuste` en
inventario; ventas no admite estados. La respuesta confirma `appliedFilters`.

El reporte de alertas acepta `search` por nombre/código; la clasificación ABC
se calcula sobre el catálogo completo antes de filtrar los resultados.
Estos cambios requieren reiniciar la API que esté ejecutando una versión anterior.

## Evaluaciones automáticas

El backend ejecuta evaluaciones al iniciar y después de cada intervalo de
`AutomaticEvaluation:IntervalSeconds` (300 segundos por defecto), con
`AutomaticEvaluation:Enabled=true`. El proceso trabaja en segundo plano, sin
bloquear ventas, inventario ni consultas. Se limita a calcular y guardar
evaluaciones; no crea compras, movimientos o pronósticos futuros publicados.

Para cada producto activo consulta hasta 52 semanas cerradas de ventas. Se
excluye la primera semana registrada, que puede ser parcial, y no se inventa
historia anterior al primer registro. Los intervalos posteriores sin ventas
registradas cuentan como cero ventas registradas, no como demanda perdida.
La semana es de lunes a domingo UTC, coherente con el pronóstico existente.

Con al menos ocho semanas completas, reserva las últimas cuatro como prueba.
Envía únicamente las anteriores a Python para entrenar y seleccionar entre
XGBoost y MA4; después envía las ventas y estimaciones de las semanas reservadas
al endpoint de métricas existente. La evaluación se identifica como
`historical_backtest`: es una prueba histórica, no validación prospectiva ni
garantía estadística por contar con ocho semanas.

También compara pronósticos `valid` guardados antes del comienzo de su primera
semana, una vez cerrado el horizonte completo, como `observed_forecast`.
Exige unidad y método compatibles, versiones, fechas consecutivas y cobertura
del historial observado. Los ejemplos precargados `synthetic_demo` no se
presentan como pronósticos validados. No utiliza semanas futuras o en curso.

Las evaluaciones incluyen SKU, nombre, tipo, origen, versiones, corte del
entrenamiento y pares semanales observado/estimado. Si existe la marca de datos
sintéticos del sistema, se informa `system_with_demo_data`, que puede incluir
mezcla con registros posteriores, sin atribuir resultados a una empresa real.

El ID SHA-256 incluye protocolo, producto y datos usados. El índice `_id`
impide duplicados; un ciclo sin cambios no recalcula resultados ya guardados.
Las correcciones del historial generan otra evaluación y conservan la anterior.
Si cambia la definición del protocolo o el modelo externo, debe incrementarse
`AutomaticEvaluationUseCase.ProtocolVersion` para reevaluar entradas sin cambios.
Dos instancias pueden repetir cómputo, pero no insertar dos evaluaciones con el
mismo ID. No hay transacción entre lecturas de ventas y pronósticos.

Si Analytics falla, se conservan los registros y el siguiente ciclo reintenta.
`GET /api/evaluaciones/estado` (permiso `AnalyticsView`) informa estado, fechas y
contadores de la última revisión del proceso actual. Ese estado se reinicia
con la API; las evaluaciones permanecen en MongoDB. La consulta de evaluaciones
admite buscar por SKU. Los endpoints manuales se conservan por compatibilidad,
pero las pantallas de Planificación no exigen listas numéricas.

## Confirmación de movimientos de demostración anteriores

Los documentos antiguos sin `Status` se presentan como `Legacy` (registro anterior
sin confirmación conservada). No se convierten implícitamente en `Completed` al
leerlos. El reporte y el historial mantienen la misma interpretación.

Con la carga sintética habilitada, el inicializador confirma únicamente movimientos
originales que coinciden exactamente en ID, producto, tipo, cantidad, motivo y
fecha con el generador de la misma versión/semilla. Exige el marcador sintético
existente y ausencia del campo `Status`; no modifica estados explícitos, registros
ajenos, existencias, cantidades ni responsables. Antes de actualizar conserva el
documento original en `metadata_sistema/synthetic-movement-status-v1:<id>` y registra
el resultado. En MongoDB standalone intención y resultado son escrituras separadas.
Los casos no reconocidos siguen pendientes de revisión, sin inventar auditoría.

## Indicadores automáticos de actividad

`GET /api/reportes/resumen` incluye `activity`: unidades en inventario de
productos activos, productos con stock positivo igual o inferior al mínimo,
unidades vendidas, unidades ingresadas/retiradas, número de ajustes confirmados,
movimientos por revisar y fecha UTC del cálculo. Se recalcula desde los datos
persistidos en cada consulta; no exige cargar mediciones antes/después.

Los totales de entradas y salidas se agregan en MongoDB y solo incluyen
movimientos `Completed`. Las salidas ya incluyen ventas: no se suman nuevamente.
Los ajustes establecen un saldo absoluto y se cuentan como operaciones aparte.
Los movimientos sin estado o con estado distinto de `Completed`/`Rejected`
se señalan para revisión y se excluyen de esos totales. Los rechazos no cuentan.
Ventas y movimientos abarcan el historial completo; los saldos corresponden al
catálogo activo actual. Son consultas independientes, no una instantánea
transaccional de todas las colecciones.

Las mediciones documentadas siguen disponibles en `/api/reportes/mediciones`
para validación y evidencia. No se deduce demanda perdida de ventas atendidas ni
exactitud física del saldo registrado. Consultar indicadores no crea mediciones,
ajustes, pronósticos o compras.

## Costos de reposición completos

La creación de productos exige costo por pedido y costo anual de mantener una
unidad mayores que cero. `PATCH /api/productos/{id}/replenishment` permite
configurar esos costos, plazo y nivel de servicio con el permiso de gestión de
productos (`ProductsCreate`). La actualización solo cambia esos parámetros;
conserva SKU, precio, stock y operaciones.

En Development, con `SeedData:Enabled=true`, el inicializador también completa
los dos costos vacíos/no positivos de los doce productos originales de la demo.
Exige el marcador `synthetic-seed.isSynthetic=true` y coincidencia de ID y SKU.
Conserva los costos válidos, no completa productos externos al catálogo y no
crea ventas para simular demanda inexistente. Los supuestos son los mismos del
catálogo inicial: S/ 25 por pedido y mantenimiento anual igual al mayor entre
20 % del precio inicial y S/ 0,50. Son parámetros sintéticos, no costos reales.
Cada cambio se registra en `metadata_sistema/synthetic-replenishment-repair-v1`.
Repetir el arranque no vuelve a modificar valores válidos ni duplica cambios.

La reparación se aplica al reiniciar el backend actualizado. Para ejecutar solo
la inicialización, sin abrir otro servidor HTTP, puede usarse en Development:

```powershell
dotnet run --project src/StockMind.API -- --DemoData:RepairOnly=true
```

Un producto nuevo sin ventas conserva su estado de historial insuficiente;
los costos completos no sustituyen demanda observada ni autorizan inventarla.

## Subsanación de reposición e indicadores

Las alertas consultan el último pronóstico válido guardado por SKU. Para usarlo,
exigen unidad `units`, método XGBoost o MA4, versiones identificadas, semanas
consecutivas y cobertura de todo el plazo de entrega desde la fecha UTC actual.
La demanda se distribuye uniformemente dentro de cada semana y alimenta el ROP.
Sin cobertura compatible se usa el histórico, con motivo explícito. El stock de
seguridad conserva la variabilidad histórica y EOQ conserva la demanda anual
histórica: cuatro semanas de pronóstico no se anualizan automáticamente.
La generación desde ventas usa las últimas 52 semanas cerradas, sin incorporar
la semana UTC en curso como si estuviera completa.

La reposición requiere cuatro semanas completas desde la primera venta, sin
rellenar semanas anteriores ficticias; se excluye la primera semana que podría
ser parcial. Las semanas intermedias sin ventas se consideran cero; la ausencia
de un registro no prueba ausencia de demanda perdida. Los cortes son lunes UTC.
`approvedIncoming` suma solo compras aprobadas y `pendingApproval` solo las
solicitudes sin aprobar; recibidas/rechazadas no se vuelven a sumar.
`inventoryPosition` es saldo más entradas aprobadas, sin modificar el saldo.

La regla se activa cuando esa posición no supera el mayor de mínimo y ROP.
Para demanda habitual, la reserva usa la variabilidad de hasta las 12 semanas
cerradas más recientes. Un historial con al menos 12 semanas, alguna venta y la
mitad o más de las semanas sin ventas se trata como intermitente. Conserva la
variabilidad del historial completo y, cuando hay 12 ventanas históricas del
plazo, protege los picos con un umbral empírico de al menos el percentil 97,5.
Las ventanas usan semanas enteras para evitar diluir una venta concentrada
cuando solo hay información semanal.

Con costos completos propone el mayor de la brecha al nivel de reposición y el
lote económico, acotado por la posición y el límite de cobertura. El límite añade
cuatro semanas de demanda media al ROP. Cuando existen ventanas de demanda
intermitente suficientes, el límite añade cinco semanas y la referencia del
lote es 1,5 veces el EOQ redondeado. La interfaz conserva EOQ como referencia.
Sin costos usa entrega más siete días y reserva. `targetStock` es el límite
de cobertura, no el objetivo obligatorio de cada pedido. Una solicitud pendiente
bloquea otra sugerencia. `planningReason`, `historyWeeks` y los estados
`SolicitudPendiente`, `CompraEnCurso`, `HistorialInsuficiente` explican el caso.
Las entradas no tienen fecha prometida en el contrato: el usuario debe verificar
su llegada; contarlas no garantiza evitar un quiebre durante la espera.

Los pronósticos conservan `selection` de Python: historial, tres cortes,
victorias, WAPE y motivo. El umbral de 10 % decide selección; no acredita una
mejora empresarial. `generate/{productId}` rechaza menos de cuatro semanas
antes de llamar al servicio. Los registros antiguos admiten `selection=null`.

El simulador sin base de datos se ejecuta desde este repositorio:

```powershell
dotnet run --project tools/StockMind.PlanningEvaluation -- ../evaluacion_mejoras/escenarios_regla_adaptativa.json ../evaluacion_mejoras/reposicion_regla_adaptativa.json
```

Compara mínimo/máximo, referencia EOQ, cobertura V2 y regla adaptativa V3 con
idéntica demanda, plazos y saldo inicial. Mantiene las fórmulas de las referencias.
Guarda costos de pedidos, almacenamiento y demanda no atendida, además de exceso
e inventario valorizado. También identifica cuántas unidades quedaron sin atender
antes de la primera recepción posible. Los costos declarados son sintéticos.
No mide tiempo humano, infraestructura ni ahorros reales.

`GET /api/reportes/mediciones` permite filtrar por `study`, `scope`, `synthetic`,
`page` y `pageSize`. `POST /api/reportes/mediciones` registra observaciones
inmutables de un periodo con fase `Before` o `After`, evidencia, origen sintético
o declarado de campo, y responsable del JWT. La escritura requiere permisos de
reportes y creación de inventario y el encabezado `Idempotency-Key`.

Las observaciones calculan quiebres (oportunidades no atendidas / oportunidades),
excedente valorizado, exactitud física (SKU coincidentes / contados) y minutos
de planificación. Exigen pares completos, numeradores válidos y fechas UTC
ordenadas dentro del periodo. Un denominador cero produce null, no 0 % ni 100 %.
Registrar un conteo no modifica existencias ni constituye aceptación empresarial:
el respaldo y la conciliación deben verificarse aparte. No se precargan mediciones
de campo ni se mezclan registros para atribuir una mejora automáticamente.

La suite normal sigue ejecutándose con `dotnet test`. Si el entorno bloquea el
socket de testhost, `tools/StockMind.LocalTests` ejecuta las mismas aserciones
unitarias dentro de un proceso. Este ejecutor no sustituye VSTest ni ejecuta
la integración MongoDB por defecto. El modo explícito `--integration ruta.json`
ejecuta las aserciones de integración existentes con TestServer y MongoDB dentro
del proceso, sin VSTest, y conserva su resultado por separado. Los ensayos de
integración usan bases temporales aisladas.

API REST construida con ASP.NET Core 8 como monolito modular y arquitectura
hexagonal. MongoDB almacena la informacion operacional y el servicio Python de
analytics realiza el entrenamiento, las predicciones y la evaluacion.

## Arquitectura

Los cuatro proyectos de `src` representan los puertos y adaptadores de la
arquitectura. Dentro de cada proyecto, `Modules` separa las capacidades de
negocio:

- `Identity`: usuarios, autenticacion, JWT y hashing.
- `Catalog`: productos y categorias.
- `Inventory`: movimientos de inventario.
- `Sales`: ventas y detalles.
- `Purchasing`: solicitudes de compra, aprobacion/rechazo y recepcion.
- `Forecasting`: predicciones, evaluaciones y puerto hacia analytics.
- `Alerts`: calculo de alertas de reposicion.
- `Reporting`: consultas consolidadas.

Cada modulo se distribuye entre cuatro capas:

- `Domain`: entidades y reglas de negocio, sin dependencias externas.
- `Application`: puertos y casos de uso.
- `Infrastructure`: adaptadores de salida para MongoDB, HTTP o seguridad.
- `Api`: adaptadores de entrada HTTP.

`src/StockMind.API` es el composition root. Solo este proyecto conecta los
modulos y configura el proceso web.

La direccion de dependencias es `API -> Application <- Infrastructure`, con
`Application -> Domain`. El dominio no depende de ASP.NET Core, MongoDB ni del
servicio de analitica.

La API utiliza el MongoDB instalado en Windows. Al ejecutar la API directamente
se conecta a `mongodb://localhost:27017`; desde Docker utiliza la direccion
equivalente `mongodb://host.docker.internal:27017`. MongoDB Compass debe
conectarse con `mongodb://127.0.0.1:27017/stockmind?directConnection=true`.

## Contratos y responsabilidades

- Angular consume exclusivamente los endpoints `/api/*` de este backend.
- C# controla autenticacion, catalogo, inventario, ventas, alertas y reportes.
- Las entradas y salidas modifican el stock; un movimiento de tipo `Ajuste`
  interpreta la cantidad como el nuevo saldo absoluto. Las ventas descuentan
  stock con una actualizacion condicionada y usan el precio vigente del
  producto en el backend.
- Aprobar una compra no modifica existencias. Solo la recepcion confirmada
  incrementa el stock y registra sus movimientos de entrada.
- Reposicion calcula ABC por ingresos, stock de seguridad y ROP con demanda
  semanal, y EOQ solo cuando existen sus tres insumos economicos.
- El modulo `Forecasting` traduce el contrato HTTP publico en camelCase al
  contrato snake_case del servicio Python; los detalles de transporte no se
  filtran hacia el frontend.
- Python entrena, predice y evalua. C# persiste la trazabilidad devuelta:
  SKU, fecha de corte, horizonte, unidad, metodo y versiones de modelo/dataset.
- Los movimientos, productos y ventas se crean mediante reglas del dominio;
  las solicitudes invalidas se responden como HTTP 400.

## Ejecucion local

Requisitos: .NET SDK 8, MongoDB y el servicio `stockmind-analytics` en el puerto
`8000`.

```powershell
dotnet restore
dotnet run --project src/StockMind.API
```

La comprobacion de salud queda disponible en `GET /health`. La configuracion se
puede sobrescribir con variables de entorno usando doble guion bajo, por ejemplo
`MongoDb__ConnectionString`, `Analytics__BaseUrl` y
`Cors__AllowedOrigins__0`. El origen de desarrollo permitido es
`http://localhost:4200`.

## Sesiones y auditoria

- Cada JWT expira en 30 minutos. La actividad comunicada por el frontend rota
  el JWT y renueva la ventana de inactividad, sin extender el limite absoluto
  de 12 horas de la sesion.
- `POST /api/auth/activity` permite que el frontend comunique actividad del
  usuario y `POST /api/auth/logout` registra el cierre voluntario o por
  inactividad.
- `sesiones_autenticacion` conserva la sesion activa y solo una huella SHA-256
  del JWT. `auditoria_autenticacion` conserva los eventos de login, emision y
  cierre con su motivo; no se almacenan JWT ni contrasenas en claro.
- El mantenimiento cierra sesiones vencidas cada minuto y limpia los
  registros efimeros de tokens cada 24 horas. La auditoria no se elimina con
  esa limpieza.

## Base de datos de desarrollo

Al iniciar la API con `MongoDb:InitializeOnStartup=true`, el backend crea los
indices de MongoDB. En el entorno `Development` y en Docker tambien activa
`SeedData:Enabled=true` para cargar un dataset sintetico reproducible solo en
las colecciones vacias. La semilla
predeterminada es `202610` y queda registrada en
`metadata_sistema` junto con la version del dataset y la zona horaria del
negocio. Incluye categorias, 12 productos, usuarios de demostracion, 120 dias
de ventas, movimientos de inventario coherentes con esas ventas y pronosticos
de muestra. Los productos y movimientos conservan un stock final auditable.

Las cuentas de desarrollo son:

| Correo | Rol |
| --- | --- |
| `dayana@stockmind.demo` | `ADMIN` |
| `milton@stockmind.demo` | `USER` |
| `oscar@stockmind.demo` | `USER` |
| `isamar@stockmind.demo` | `ANALYST` |

La contrasena inicial es `StockMind-123`. En Docker puede reemplazarse con
`SEED_DEFAULT_PASSWORD`; en ejecucion local, con
`SeedData__DefaultPassword`. El sembrado no elimina ni reemplaza datos
operacionales existentes.

El catálogo del sidebar se administra en las colecciones `modulos`,
`submodulos`, `vistas` y `acciones`. La ruta vive en `vistas`, mientras que
`modulos` y `submodulos` definen la jerarquía y el orden. Este catálogo se
inicializa cuando las colecciones están vacías incluso si la semilla sintética
está desactivada. `GET /api/navigation/sidebar` devuelve únicamente las vistas
y acciones autorizadas para los roles del JWT. `GET /api/usuarios` está
restringido a `ADMIN` y pagina en MongoDB mediante `page`, `pageSize` y
`search`; nunca expone `PasswordHash`.

## Pruebas

### Reintentos y auditoria de inventario

`POST /api/ventas` y `POST /api/inventario` requieren la cabecera
`Idempotency-Key` (1 a 128 caracteres, sin caracteres de control). El cliente
genera una clave para cada intencion y conserva la misma clave y cuerpo hasta
recibir confirmacion. Una clave ausente devuelve 400. El ambito incluye tipo
de operacion y usuario del JWT; no se acepta un responsable enviado por el cliente.

La coleccion `operaciones_idempotentes` utiliza su indice unico `_id` para
reservar la operacion antes de modificar stock. Al repetir una venta completada
devuelve el mismo ID, fecha, detalles y precios originales sin descontar otra
vez, incluso si el stock ya se agoto o cambio el precio del catalogo. Un cuerpo
distinto con la misma clave devuelve 409. Las solicitudes simultaneas con la
misma clave reciben el resultado completado o 409 mientras se procesa.
`createdAtUtc` se devuelve en UTC con precision de milisegundos tanto al crear
como al recuperar y listar ventas, conservando la precision persistida en BSON.

El ajuste exige motivo y conserva `createdBy`, `previousStock`, `newStock`,
`createdAtUtc` y `status` en `GET /api/inventario`. Se escribe la intencion de
auditoria antes de modificar el saldo mediante comparacion del saldo anterior.
Si otra operacion cambio ese saldo, el ajuste devuelve 409 sin sobrescribirlo.
Los movimientos historicos sin esos campos se muestran como no registrados.

MongoDB standalone no ofrece una transaccion entre estos documentos. Ante una
interrupcion, la reserva queda en `Processing` o `NeedsReview` y los reintentos
reciben 409. No expira ni se elimina automaticamente: el operador debe cotejar
`ResourceId`, venta, movimientos y saldo antes de conciliar. Una intencion de
ajuste en `Processing` no prueba que su saldo se aplico. No borrar la reserva
ni generar otra clave para una operacion con resultado desconocido. Conservar
la evidencia de conciliacion y comprobar todos los documentos antes de marcar
una reserva completada. El sistema no incorpora conciliacion automatica ni
garantiza atomicidad multidocumento durante una caida del proceso. Las ventas
conservan su compensacion para fallos controlados; los fallos ambiguos requieren
revision. Para produccion queda pendiente validar transacciones en replica set
o un mecanismo completo de recuperacion.

Las pruebas MongoDB nuevas utilizan una base aleatoria `stockmind_regression_*`
en el servicio local `127.0.0.1:27017`, o la conexion `STOCKMIND_TEST_MONGO` de CI.
La API de pruebas y sus repositorios reciben explicitamente esa misma base
temporal mediante DI; se comprueba su identidad antes de ejecutar los casos.
Nunca utilizan la base operacional. MongoDB debe estar activo antes de ejecutarlas.

```powershell
dotnet test
```

## Docker

```powershell
docker compose up --build
```

Este comando levanta solamente la API. MongoDB debe estar instalado y activo
en Windows en el puerto `27017`. Analytics se inicia desde su repositorio en el
puerto `8000`; la API alcanza ambos servicios mediante `host.docker.internal`.

Antes de desplegar, reemplaza la clave JWT de desarrollo. El inicio de sesion
consulta la coleccion `usuarios`; las cuentas deben almacenarse con una
contrasena generada por el `PasswordHasher` del modulo Identity.
