# anulacion-req-venta-dialogo

Objetivo: corregir la anulación de requerimientos de venta (estado 13) y llevar anulación y aprobación al diálogo de progreso de transferencias. Rama `release` (commit y rama: preguntar antes). Runner: xunit (`dotnet test SIGEFA.Tests`, net48) en la VM win10, carpeta `C:\Users\qemu\Documents\sigefa_verify_anulacion`; integración contra la BD local `192.168.122.1:3307`.

## Specs

- S1. La anulación con extorno exige `stockactual >= requerido`. Con `stockdisponible = 0` y actual suficiente "debe permitir anular; actual insuficiente debe seguir rechazando".
- S2. "Verifica que el disponible final del almacén solicitante no quede negativo": con factura del pedido se exige además `disponible >= requerido` (aprobado por el usuario).
- S3. Diálogo de anulación (estados 13 y 7): "Segundos por paso y tiempo total (mostrarTiempo en FrmTPenPedido.cs), con el mismo ancho y alto que la aceptación de transferencias"; "Frases cortas y simples, una línea por producto en salida (↓) e ingreso (↑)".
- S4. Pasos finales "Revisar que todo quedó bien" y "Guardar todo".
- S5. "Si algo falla, solo el paso que falló queda en Error; el resto queda Pendiente."
- S6. "Reutiliza frmProgresoOperacion; no crees otro diálogo ni rompas transferencias." No duplicar el medidor de tiempos.
- S7. Aprobación (`frmReqAlmacen.cs`, `ReqVentaAprobacion.cs`): mismo formato. Solo presentación: "no cambies la lógica, las validaciones ni las transacciones". Si confirma por etapas, no mostrar "Guardar todo" y explicar qué queda grabado si falla. **Requiere plan aprobado antes de tocar código.**
- Restricciones: producción solo lectura; no tocar `frmNotadeCredito.cs`; .NET Framework 4.8.

- S8. (reemplaza "no cambies las transacciones" de S7) "tiene que ser en una sola transaccion no en multiples"; diálogo con "Revisar que todo quedó bien" y "Guardar todo".

- S9. (reemplaza S2 para facturados) "no bloquees la anulacion cuando el pedido ya esta facturado. Por decision del usuario".

- S10. Mensajes de error claros: "tanto en almacen, producto, el producto si lo quiero con su codigo, el almacen si lo quiero su nombre completo". Hecho: 551/551 en VM, sin commit.

## Tasks

- T1 (S1, S2) validación de stock. Inline. Estado: listo, sin commit (RED 2 fallos; GREEN en VM).
- T2 (S3-S6) diálogo de anulación. Inline. Estado: listo, sin commit (RED 8 fallos; 541/541 y build Debug|x86 en VM). Falta prueba visual del usuario.
- T3 (S7) plan del diálogo de aprobación. Inline. Estado: plan presentado y reemplazado por T4.
- T4 (S8) aprobación en una sola transacción con el diálogo nuevo. Inline. Estado: listo, sin commit (RED 6 fallos; 548/548 y build Debug|x86 en VM). Falta prueba visual.

## Log

- L1 (2026-12-22): pedido original: corregir la anulación de requerimientos de venta (estado 13) y actualizar su diálogo de progreso al formato de transferencias. Caso: RQAL 004-00006951 (id 12728, producto 9578, 35 und, solicitante 4, despacho 3, sin facturar), "Stock insuficiente... Stock actual: 35.00, disponible: 0.00, requerido: 35".
- L2: usuario aprobó el plan y pidió correr las pruebas en la VM; agregó S7 ("Muéstrame el plan antes de tocar código").
- L3: confirmado en producción (solo lectura) 12728: estado 13, actual 35, disponible 0, pedido 505442 sin factura. No existe en la BD local. Línea base en VM: 533/533.
- L4: 8416 (único estado 13 en BD local) está facturado; la prueba de disponible 0 lo desvincula dentro de una transacción revertida. BD local intacta.
- L5: la prueba de jerga prohibía "Guarda" y chocaba con "Guardar todo"; ahora prohíbe los nombres de SP.
- L7: usuario decidió una sola transacción y aprobó el plan ("si"). Candados de requerimiento y serie antes de leer; prueba real con SAVEPOINT confirma que un fallo en el ingreso no deja nada. La ruta legacy btnAprobar_Click sigue por etapas.
- L6: review assess = high (item 2); revisión nativa y verificador independiente pendientes hasta tener commit autorizado.
