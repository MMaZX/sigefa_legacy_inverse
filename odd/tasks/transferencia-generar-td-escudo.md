# transferencia-generar-td-escudo

Estado (2026-12-16): T1-T3 escritos, sin compilar ni probar (no hay dotnet aquí). T4 pendiente. Segundo ODD derivado de `transferencia-aceptar-escudo` (misma infraestructura: `Db`, `frmProgresoOperacion`, `VentaCierreRuta=nueva`).
Rama: `release` (commits directos). Espejo Engram: `odd/transferencia-generar-td-escudo/tasks`.

## Specs

- **S1.** Generar la transferencia directa desde el botón "Generar TD" de `frmReqAlmacen` (`BtnGenerarTD_Click`) corre en **una sola transacción explícita**: transferencia, registro en el requerimiento, detalle completo, cantidades pendientes y estado del requerimiento. Todo se confirma junto o se revierte junto.
- **S2.** Idempotencia por cantidades, no por "una TD por requerimiento" (un requerimiento puede tener varias TD porque se despacha por partes: p. ej. el 12175 tiene 4). Dentro de la transacción se bloquea la fila del requerimiento y sus líneas (`SELECT ... FOR UPDATE`), se relee `cantidad_pendiente` y se rechaza si lo pedido ya no cabe. Un segundo clic o una segunda PC ve el pendiente ya descontado y no escribe nada.
- **S3.** La numeración de la serie 14 del almacén de despacho se lee con un `SELECT ... FOR UPDATE` sobre `serie` dentro de la misma transacción, para que dos generaciones simultáneas no tomen el mismo número.
- **S4.** Un fallo al guardar **cualquier** producto del detalle revierte todo (hoy el `foreach` ignora el resultado de `insertdetalle`).
- **S5.** Panel de pasos modal sin cancelar (`frmProgresoOperacion`), con un paso por producto, segundos por paso y tiempo total; botón bloqueado mientras corre; errores con número, SqlState y mensaje de MySQL, sin diálogos sueltos; el error se registra en la bitácora local.
- **S6.** Verificación final con SQL plano dentro de la transacción: la transferencia tiene el requerimiento, está pendiente y activa, tiene tantas líneas y la misma cantidad que lo pedido, y ninguna línea del requerimiento quedó con pendiente negativo. Si no cuadra, se revierte.
- **S7.** La ruta legacy queda intacta tras `VentaCierreRuta=nueva` (`git diff -w` solo con líneas agregadas). Los demás llamadores de `Aprobar` siguen fuera de alcance.

## Evidencia (2026-12-16)

- `BtnGenerarTD_Click` (`frmReqAlmacen.cs:1352`): abre `frmInterReqAlmTransf`, inserta la transferencia, `registrarTransferencia`, inserta cada detalle ignorando el resultado, `actualizaCantidadPendienteReqAlmacen` y `actualizaEstadoReqAlmacen(…, 10)`. Sin transacción.
- Bug de acumulación: `obtenerDetalleParaTransferencia` hace `transfer.MontoBruto += …` sobre el campo `transfer` y nunca lo reinicia; un segundo clic acumula los montos del primero.
- `GenerarDatosParaIntermedioTransferencia` lista las líneas con `cantidad_pendiente > 0`. `ActualizaCantidadPendienteReqAlmacen` recalcula `cantidad_pendiente = cantidad_confirmada - SUM(detalletransferencia.cantidad con estado = 1)` recién al final: entre medias dos clics ven el mismo pendiente.
- El botón es visible si el estado del requerimiento no es 7 ni 12 y hay líneas pendientes.
- Los `CALL` ya están verificados contra `information_schema` en `ReqVentaAprobacion`: `GuardaTransferencia` (24), `GuardaDetalleTransferencia` (24), `RegistrarTransferenciaRequerimientoAlmacen` (3), `ActualizaCantidadPendienteReqAlmacen` (1), `ActualizaEstadoReqAlmacen` (2).

## Tasks

- [~] **T1** (S1-S4, S6) `TransferenciaGeneracionService` con transacción, bloqueos, errores y verificación + 15 pruebas unitarias (`TransferenciaGeneracionServiceTests`). Ruta: inline.
- [~] **T2** (S5) Textos y pasos del panel (un paso por producto, frases cortas). Ruta: inline.
- [~] **T3** (S5, S7) Enchufado en `BtnGenerarTD_Click` tras `VentaCierreRuta=nueva` (`git diff -w`: solo líneas agregadas); candado `generandoTD` desde el primer clic; los datos se extraen sin tocar `transfer` ni la grilla. Ruta: inline.
- [ ] **T4** Compilar, pruebas en la VM y prueba manual del usuario. Pendiente de autorización de la VM.

## Log

- **L1 (2026-12-16, usuario, original):** "hay un boton que se llama Generar TD que aparece en los datos del requerimiento, opino yo que ahi hay que protegerlo de doble clicks y hacer el tasklist también, no lo crees?" y luego "Sí, arma el ODD".
- **L2 (decisión de diseño):** como en el ODD anterior, no se corrigen datos históricos; el escudo es hacia adelante.
- **L3 (2026-12-16, usuario):** "los dialogos tambien los deberias actualizar asi como actualizamos los dialogos al aceptar transferencia al rechazar transferencia y al generar td tambien hagamos frases cortas y entendibles no tan tecnicas realmente." **Hecho:** aceptar, rechazar y generar TD usan frases cortas ("¿Sigue pendiente la transferencia?", "Marcar la transferencia como aceptada", "Actualizar el requerimiento", "Revisar que todo quedó bien", "Guardar todo"); los errores empiezan con una frase simple ("No se pudo aceptar la transferencia. No se guardó nada.") y dejan el detalle de MySQL en un párrafo aparte "Detalle técnico". Rechazar ahora también tiene el paso "Revisar que todo quedó bien".
