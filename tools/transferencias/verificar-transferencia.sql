-- Revision de solo lectura de transferencias entre almacenes. No modifica nada.
-- Uso: reemplace 20900 por el codigo de la transferencia (columna codTransDir de la tabla transferencia).
-- El bloque 1 es el mismo SQL que corre SIGEFA como "verificacion final" antes de confirmar una aceptacion.

SET @codTrans = 20900;

-- 1) Una transferencia aceptada debe tener: 1 salida, 1 ingreso, las mismas lineas y la misma cantidad en las tres,
--    pendiente = 0, activa = 1 y quien la atendio.
SELECT
  (SELECT COUNT(*) FROM notasalida WHERE codTransferecia = @codTrans) AS salidas,
  (SELECT COUNT(*) FROM notaingreso WHERE codTransferencia = @codTrans) AS ingresos,
  (SELECT COUNT(*) FROM detalletransferencia WHERE codTransDir = @codTrans) AS lineasTransferencia,
  (SELECT COUNT(*) FROM detallenotasalida d JOIN notasalida n ON n.codNotaSalida = d.codNotaSalida WHERE n.codTransferecia = @codTrans) AS lineasSalida,
  (SELECT COUNT(*) FROM detallenotaingreso d JOIN notaingreso n ON n.codNotaIngreso = d.codNotaIngreso WHERE n.codTransferencia = @codTrans) AS lineasIngreso,
  (SELECT IFNULL(SUM(cantidad), 0) FROM detalletransferencia WHERE codTransDir = @codTrans) AS cantidadTransferencia,
  (SELECT IFNULL(SUM(d.cantidad), 0) FROM detallenotasalida d JOIN notasalida n ON n.codNotaSalida = d.codNotaSalida WHERE n.codTransferecia = @codTrans) AS cantidadSalida,
  (SELECT IFNULL(SUM(d.cantidad), 0) FROM detallenotaingreso d JOIN notaingreso n ON n.codNotaIngreso = d.codNotaIngreso WHERE n.codTransferencia = @codTrans) AS cantidadIngreso,
  (SELECT pendiente + 0 FROM transferencia WHERE codTransDir = @codTrans) AS pendiente,
  (SELECT estado + 0 FROM transferencia WHERE codTransDir = @codTrans) AS activa,
  (SELECT userAtendio FROM transferencia WHERE codTransDir = @codTrans) AS atendio;

-- 2) Las notas de esa transferencia, una por fila (almacen y fecha de registro).
SELECT 'salida' AS tipo, codNotaSalida AS codNota, codAlmacen, fechaRegistro FROM notasalida WHERE codTransferecia = @codTrans
UNION ALL
SELECT 'ingreso', codNotaIngreso, codAlmacen, fechaRegistro FROM notaingreso WHERE codTransferencia = @codTrans
ORDER BY fechaRegistro;

-- 3) Transferencias con mas de una nota de salida o de ingreso (los duplicados historicos y cualquier nuevo).
SELECT 'salida' AS tipo, codTransferecia AS codTransferencia, COUNT(*) AS notas
FROM notasalida WHERE codTransferecia > 0 GROUP BY codTransferecia HAVING COUNT(*) > 1
UNION ALL
SELECT 'ingreso', codTransferencia, COUNT(*)
FROM notaingreso WHERE codTransferencia > 0 GROUP BY codTransferencia HAVING COUNT(*) > 1
ORDER BY codTransferencia DESC;

-- 4) Notas de la ruta nueva: la columna unica solo se llena desde la migracion en adelante.
--    Si una transferencia aceptada por la ruta nueva aparece aqui con NULL, no paso por la ruta nueva.
SELECT 'salida' AS tipo, COUNT(*) AS conColumnaUnica FROM notasalida WHERE codTransferenciaUnica IS NOT NULL
UNION ALL
SELECT 'ingreso', COUNT(*) FROM notaingreso WHERE codTransferenciaUnica IS NOT NULL;

-- 5) Aceptadas (pendiente = 0, activa = 1) que NO tienen exactamente 1 salida y 1 ingreso, de las ultimas 200.
SELECT t.codTransDir,
       (SELECT COUNT(*) FROM notasalida WHERE codTransferecia = t.codTransDir) AS salidas,
       (SELECT COUNT(*) FROM notaingreso WHERE codTransferencia = t.codTransDir) AS ingresos
FROM (SELECT codTransDir FROM transferencia WHERE pendiente = 0 AND estado = 1 ORDER BY codTransDir DESC LIMIT 200) t
HAVING salidas <> 1 OR ingresos <> 1;
