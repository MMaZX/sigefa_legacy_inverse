# transferencia-aceptar-escudo

Estado (2026-12-16): T1-T4 y el lado SIGEFA de T5 **escritos, sin compilar ni probar** (no hay dotnet en esta máquina; falta la VM). Migración de la columna única aplicada en dev por `api-laravel-gr`; producción pendiente de la auditoría del usuario.
Rama: `release` (commits directos, sin PRs). Espejo Engram: `odd/transferencia-aceptar-escudo/tasks`.
Ejecutor de pruebas: no hay runner en la ruta legacy; las pruebas de integración van contra la BD dev (ver `SIGEFA.Tests`).

## Specs

- **S1.** Aceptar una transferencia (`btnAprobar_Click`, `F2TransferenciaEntreAlmacenes`) es **una sola transacción explícita** (`MySqlConnection.BeginTransaction`, sin `TransactionScope`): bloquear la transferencia, validar que siga pendiente, nota de salida + detalle (almacén origen), nota de ingreso + detalle (almacén destino), `AprobarTransferencia`, `AgregarUsuarioAtendioTransferencia` y actualizar la cantidad pendiente del requerimiento. Todo se confirma junto o se revierte junto.
- **S2.** Idempotencia: dentro de la transacción, `SELECT ... FOR UPDATE` sobre la fila de `transferencia`. Si ya no está pendiente, se aborta sin escribir nada y el panel dice quién y cuándo la atendió.
- **S3.** Escudo en la BD: una transferencia (o un extorno, que es otra transferencia) genera exactamente **1 nota de salida y 1 nota de ingreso**, de ahora en adelante. Los duplicados históricos **no se corrigen ni se revierten** (decisión del usuario, L5): la protección debe convivir con ellos, es decir, afectar solo inserciones nuevas. Mecanismo a decidir en T5 (ver L4).
- **S4.** Panel modal tipo tasklist, sin cancelar, en hilo de fondo, como el del cierre de venta (`frmVentaCierreProgreso`): muestra qué paso hace y no congela la ventana. El botón Aprobar queda bloqueado mientras corre.
- **S5.** Si hay error, el panel se detiene y muestra el error exacto (procedure, paso, `Number`, `SqlState`, mensaje). Nada de `MessageBox` suelto; se registra con el mismo mecanismo que `VentaCierreRegistroErrores`.
- **S6.** Rechazar (`btnRechazar_Click`) recibe el mismo tratamiento: una transacción, bloqueo, idempotencia y panel.
- **S7.** El flujo legacy queda intacto detrás de la bandera `VentaCierreRuta=nueva` (o una bandera propia equivalente) y se verifica con `git diff -w`.
- **S8 (fuera de alcance).** Los otros llamadores de `Aprobar` (`frmRTransferencia`, `FrmTPenPedido`, `frmReqAlmacen`, `frmPedidosPendientes`, `frmVenta2019`, `frmVentas`, `frmNotadeCredito`) **no se tocan**. Van en otro ODD, porque hay que probar primero el flujo al pedir un requerimiento.

## Tasks

- [x] **T0** ~~Informe/limpieza de duplicados históricos~~ **Descartada** por el usuario (L5). Sin commit.
- [~] **T1** (S1, S2, S5) Servicio de aceptación con transacción, bloqueo e idempotencia: `SIGEFA.Administradores/TransferenciaAtencion/`. 21 pruebas unitarias con consultor falso (incluida doble ejecución). Falta la prueba de integración contra la BD dev (T6). Ruta: inline. Commit: ver abajo
- [~] **T2** (S6, S2, S5) Servicio de rechazo, mismo archivo. Ruta: inline. Commit: ver abajo
- [~] **T3** (S4, S5) Panel: se reutiliza `frmProgresoOperacion` (sin cancelar, error exacto y botón copiar) con los pasos de `TransferenciaAtencionTextos`. Ruta: inline. Commit: ver abajo
- [~] **T4** (S1-S7) Enchufado en `F2TransferenciaEntreAlmacenes` tras `VentaCierreRuta=nueva`; botones bloqueados mientras corre; `git diff -w` solo con líneas agregadas. Ruta: inline. Commit: ver abajo
- [~] **T5** (S3) Escudo en la BD, opción (b) (L4, L6): columna nueva nullable + índice único en `notasalida` y `notaingreso`. La **migración la escribe y corre la sesión `api-gr-system`**, auditada por el usuario antes de enviarla; este repo solo consume la columna. **Risk: item 1 (esquema)**. Lado SIGEFA hecho: el servicio llena `codTransferenciaUnica` si la columna existe (si no, sigue protegido por S1+S2 y la comprobación de notas previas). Commit: ver abajo
- [ ] **T6** Prueba manual en la VM + verificador independiente (por T5). Ruta: delegada (verify). Commit: -

## Log

- **L1 (2026-12-16, usuario, original):** "necesito algo que me asegure por completo que no se duplique la creacion de la aceptacion de una transferencia es mas cuando nosotros hacemos una aceptacion necesito que me salga el panel que tenemos en venta por ejemplo que cuando sale el panel sale un tipo tasklist que me dice que esta haciendo y no congela la venta y si hay un error ya no salta un error en un dialogo sino que se detiene y me muestra el error directamente, asi que necesito hacer eso puntualmente. necesito armar un escudo frente a esto y armar una transaccion correcta y refactorizar correctamente el flujo de aceptar transferencia y rechazar transferencia."
- **L2 (2026-12-16, usuario):** "tanto una transferencia entre almacenes como un extorno osea la anulacion de una transferencia siempre hacen 1 salida y 1 ingreso en el almacen origen y destino respectivamente y en la anulaicon es al reves [...] asi que es eso tal cual. por el momento quedan fuera y lo armamos en otro odd porque hay que probar el flujo cuando se pide requerimiento."
- **L3 (evidencia, 2026-12-16, producción solo lectura):**
  - `F2TransferenciaEntreAlmacenes.cs:696-970`: la salida y el ingreso usan dos `TransactionScope` distintos; `Aprobar`/`atendido` van fuera de transacción; no hay candado contra doble clic ni se relee el estado.
  - Permisos: 138 "Aceptar Transferencia", 139 "Rechazar Transferencia" (módulo Almacen > Transferencia Dir.).
  - Índices `idx_notasalida_cod_transferencia` y `idx_notaingreso_cod_transferencia` **no son únicos**.
  - Duplicados históricos: 20 transferencias con más de una `notasalida` y 11 con más de un `notaingreso`. Ejemplo: la 17844 tiene **6 salidas** (mismo almacén 3, entre 09:16 y 11:06 del 2025-10-18) y solo 1 ingreso: consistente con salidas confirmadas y el ingreso fallando a medias, reintentado varias veces. La 19868 y la 15402 tienen pares completos repetidos (la segunda de la 19868 con `estado` en 0).
  - `AprobarTransferencia` actualiza `transferencia` y `detalletransferencia` (pendiente=0, EstadoTrnas=1).
- **L4 (decisión abierta para T5):** un índice único sobre las columnas actuales **fallaría** con los duplicados históricos. Alternativas que no tocan filas viejas: (a) trigger `BEFORE INSERT` en `notasalida`/`notaingreso` que rechace una segunda nota para la misma transferencia; (b) columna nueva nullable con índice único, que solo llena la ruta nueva (los NULL no chocan). Antes de elegir hay que confirmar que ningún flujo legítimo inserte una segunda nota con la misma transferencia (en la 19868 hay un par con `estado` en 0 que podría venir de una anulación). La primera línea de defensa sigue siendo S1+S2 (transacción + bloqueo), que no depende de la BD.
- **L6 (2026-12-16, usuario):** "mi recomendacion tambien es la b, pero esas acciones en la base de datos deberian aplicarse en produccion y debo saber que migraciones vas a hacer, por lo tanto las migraciones las va a correr: la sesion api-gr-system [...] voy a auditar lo que mandes a migrar aunque sea dev, no quiero que hagas cambios que no los ve el api de laravel para las migraciones." **Decisión:** T5 usa la opción (b) (columna nueva nullable con índice único). **Regla:** este repo no ejecuta DDL en ninguna BD (ni dev); toda migración la escribe y corre la sesión `api-gr-system` (Laravel), y el usuario audita el texto antes de que se envíe.
- **L5 (2026-12-16, usuario):** "sinceramente no haremos ningun rollback o correccion de esos duplicados, ya estamos al tanto de esos duplicados, la cuestion es que no pase de ahora en adelante."
- **L7 (2026-12-16, implementación, sin compilar):**
  - Decisiones de fidelidad con el legacy: nota de ingreso con monto bruto 0 y moneda 1 (igual que el legacy); `CodSerie` real en ambas notas (el legacy usaba `int(txtSerie)` en la de ingreso); comentario recortado a 60; usuario de la nota = quien creó la transferencia y usuario del detalle = sesión (como el legacy).
  - Protección adicional no pedida en la migración: si la transferencia ya tiene una nota de salida o de ingreso (p. ej. una salida huérfana como la de la 17844) la ruta nueva **no crea otra** y avisa; esos casos viejos hay que resolverlos aparte.
  - Si la columna `codTransferenciaUnica` no existe en la BD (producción antes de la migración), la ruta nueva funciona igual con S1+S2; con la columna, el índice único cierra la carrera entre dos PCs.
  - Rechazo: una transferencia rechazada queda con `pendiente=1, estado=0` (así lo deja `RechazarTransferencia`), por eso "pendiente" = `pendiente=1 AND estado=1`.
  - Pendiente: compilar y correr `SIGEFA.Tests` en la VM (requiere autorización explícita del usuario) y una prueba de integración contra la BD dev que lea lo guardado (regla del repo para CALL posicionales).
