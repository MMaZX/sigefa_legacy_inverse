# venta-cierre-posteriores

Estado (2026-12-16): código escrito, sin compilar ni probar (no hay dotnet aquí). Migración **redactada, pendiente de la auditoría del usuario** antes de enviarla a `api-laravel-gr`. Ya funciona sin la migración (detecta las columnas).
Rama: `release` (commits directos). Continúa `odd/tasks/venta-cierre-bitacora.md`.

## Specs

- **S1.** Cuando falla algo **después de guardar** la venta (despacho, código de barras, comprobante electrónico, impresión), el **mensaje completo** de cada advertencia queda en la bitácora (`venta_cierre_log_evento`), sin romper el flujo: la venta ya está confirmada y nada de esto cambia su resultado ni interrumpe los pasos siguientes.
- **S2.** El panel "Cierre de venta" muestra los **segundos de cada paso** (columna "Seg.") y una fila final "Tiempo total".
- **S3.** Los mensajes del panel son **frases entendibles**, no técnicas ("El despacho 9596 se creó, pero no se pudo imprimir: la impresora configurada no existe en esta PC."). El detalle técnico sigue disponible (se copia con "Copiar detalle") y se guarda aparte.
- **S4.** Si la bitácora necesita columnas nuevas, la migración la escribe y corre `api-laravel-gr` (Laravel) tras la auditoría del usuario; este repo no ejecuta DDL.

## Evidencia (2026-12-16)

- Venta 530981 (pedido 500062, almacén G17-LM): tres advertencias reales: impresora inválida al imprimir el despacho 9596, certificado digital ausente en `C:\DOCUMENTOS-…\certificado_lm_2025_2028.pfx` y `Unknown column 'PV.DocumentoReferenciaAnticipo'` al imprimir el comprobante 001-39323.
- Los pasos posteriores **no pasan por `IProgress`**; los ejecuta `frmVentaCierreProgreso.ejecutarAccionesPostCierre` y hoy solo quedan en el log local `%LOCALAPPDATA%\SIGEFA\` y en el cuadro de texto del diálogo. La bitácora en BD se cierra (`Finalizar`) al confirmar la transacción, antes de esos pasos.
- `venta_cierre_log_evento.detalle` es `varchar(300)`: no cabe un mensaje con tipo, causa, contexto y pila.
- `venta_cierre_log_evento.resultado` es `enum('OK','ERROR','INFO')`: una advertencia no es un error (la venta quedó guardada).

## Diseño

- `VentaCierreServiceConBitacora.RegistrarPosteriores(...)` anota los pasos en la bitácora de cada pedido (el servicio guarda la sesión del cierre; `BitacoraCierre.LogId` expone el id). Nunca lanza.
- `BitacoraPosteriores` (IConsultor, conexión aparte en autocommit): lee las capacidades de la BD y, si las columnas nuevas existen, guarda `ADVERTENCIA` y `detalle_completo` y suma `advertencias` en la cabecera; si faltan, guarda `INFO` con el texto `ADVERTENCIA: …` recortado a 300 para no perder el aviso.
- `MensajesAmigablesCierre` (función pura) traduce los mensajes conocidos y, para los demás, nombra el paso y conserva la primera línea.
- `frmVentaCierreProgreso`: columna "Seg." (reloj por fila: arranca en "En curso" y se detiene al terminar), fila "Tiempo total", texto en dos bloques ("Qué pasó" en frases simples y "Detalle técnico") y registro en la bitácora al terminar los pasos posteriores.

## Migración propuesta (a auditar; la corre `api-laravel-gr`)

1. `venta_cierre_log_evento`: agregar `detalle_completo MEDIUMTEXT NULL` (mensaje completo, sin recorte).
2. `venta_cierre_log_evento.resultado`: ampliar el enum a `('OK','ERROR','INFO','ADVERTENCIA')`.
3. `venta_cierre_log`: agregar `advertencias INT NULL` (cantidad de advertencias posteriores al guardado).
4. Sin backfill, sin triggers, sin tocar índices. `down()`: pasar a `ERROR`… **ver nota**: antes de reducir el enum hay que convertir las filas `ADVERTENCIA` a `INFO`; luego quitar `advertencias` y `detalle_completo`.
5. Antes de producción: mostrar el SQL (`--pretend`) y correr solo con `--path`.

## Tasks

- [~] **T1** (S1, S4) `BitacoraPosteriores`, `PasoPosteriorBitacora`, `RegistrarPosteriores` y 6 pruebas. Ruta: inline.
- [~] **T2** (S3) `MensajesAmigablesCierre` y 14 pruebas con los mensajes reales de la venta 530981. Ruta: inline.
- [~] **T3** (S2, S3) Panel: columna "Seg.", fila total, texto en dos bloques, registro al terminar. Ruta: inline.
- [ ] **T4** (S4) Migración vía `api-laravel-gr` tras la auditoría. Pendiente.
- [ ] **T5** Compilar, pruebas en la VM y prueba manual del usuario.

## Log

- **L1 (2026-12-16, usuario, original):** "cuando falla después de guardar quiero guardar el mensaje completo de lo que está despues de guardar, pero no rompe el flujo que debe seguir osea lo unico que hace es guardar esas advertencias o errores dependiendo de lo que haya pasado. Adicional a ello, tengo entendido que aqui en esta vista que es la de cierre de venta, deberiamos poder ver los segundos tambien y tambien deberiamos colocar los mensajes más entendibles y adicional a ello donde se guarda la informacion que es la tabal de venta_cierre_log creo si necesitamos agregar más informacion acerca de los errores que vamos a guardar le pasamos a api-laravel-gr y ya se encarga de eso correctamente".
- **L2 (2026-12-16):** regla de sesión del usuario: todo cambio se commitea y se sube a `release` en esta sesión.
