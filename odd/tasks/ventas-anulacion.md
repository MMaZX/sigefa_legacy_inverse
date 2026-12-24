# Anular venta sin nota de crédito en una sola transacción

Rama: feat/ventas-anulacion (desde release ea769d0). Entrega: ask-on-risk. Runner: SIGEFA.Tests (xunit, net48; solo en la VM Windows).

## Specs
- S1. Pedido: "quiero anularla cuando no es nota de credito y quiero hacer una sola transaccion ordenando y reutilizando la pantalla de tareas con segundos".
- S2. "si se revierte toda la anulacion y la venta queda como estaba."
- S3. "si hay que crear las variables de esas clases se llamaria AnulacionVenta*".
- S4. "necesito que los mensajes de cada tarea sean simples como los las otras implementaciones".
- S5. Solo con `VentaCierreRuta=nueva`; la ruta legacy y la nota de crédito no cambian (regla de AGENTS.md).

## Tasks
- T1 (S1,S2,S3,S4) servicio, datos y textos `AnulacionVenta*`, pruebas. Inline. Escrito, sin compilar.
- T2 (S1) `ReqVentaAnulacionConExtorno.AnularDesdeVenta`. Inline. Escrito, sin compilar.
- T3 (S1,S5) frmVentas usa el diálogo de pasos. Inline. Escrito, sin compilar.

## Log
- L1 (usuario): "consulta en el reporte de lista de ventas, hay un boton de anular venta, que funciona de dos maneras que puedes crear una nota de credito y otra que es anularla porque no ha sido enviada a sunat. quiero anularla cuando no es nota de credito y quiero hacer una sola transaccion ordenando y reutilizando la pantalla de tareas con segundos qu hemos implementado ultimo".
- L2. Dev: 7678 ventas tienen el requerimiento en estado 11 con 1 transferencia aprobada. El extorno existente solo admite 13, por eso T2 agrega una entrada propia para venta.
- L3. Paridad con legacy: requerimiento y extorno solo si hay despacho y exactamente 1 transferencia aprobada sin extorno; con 0 no se toca. Con más de 1 se revierte todo (S2).
- L4. Sin compilador en Linux: código y pruebas sin compilar ni ejecutar. Ensayo SQL en dev con ROLLBACK (venta 530982): anulación, pago, ingreso y despacho OK y revertidos. La devolución de transferencia no se ensayó.
- L5. Pendiente: build y `dotnet test SIGEFA.Tests` en la VM, prueba manual (contado, crédito, con transferencia, en dólares, con fallo forzado). Risk: item 1 (anula datos guardados).
