# StockMind Backend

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
