-- =====================================================================
-- Registrar el SenseFace 3A como biométrico PUSH  (BD DE DESARROLLO 9089)
-- No cambia la estructura: solo guarda el número de serie en num_serie.
-- =====================================================================
--
-- PASO 1 (en la aplicación de biométricos, conectada a DESARROLLO):
--   Terminales -> dar de alta el biométrico con:
--     IP            : 192.9.52.3
--     Municipio, ubicación y descripción: los que correspondan
--     Marcar la casilla de INACTIVO (status = 'I'), para que el Poleo
--     no intente conectarse por zkemkeeper (puerto 4370 cerrado en PUSH).
--   Anotar el id_biometrico que se le asignó.
--
-- PASO 2: reemplazar :ID por ese id_biometrico y ejecutar:

-- Revisar antes (debe salir 1 renglón con num_serie = 1)
SELECT id_biometrico, ip_biometrico, num_serie, descripcion, status, status_inc, tabla
  FROM config_biometricosn
 WHERE id_biometrico = :ID;

-- Guardar el número de serie (el receptor identifica al aparato por este valor)
UPDATE config_biometricosn
   SET num_serie = 'VGU6253300380'
 WHERE id_biometrico = :ID
   AND ip_biometrico = '192.9.52.3';

-- Verificar
SELECT id_biometrico, ip_biometrico, num_serie, descripcion, status
  FROM config_biometricosn
 WHERE num_serie = 'VGU6253300380';

-- ---------------------------------------------------------------------
-- IMPORTANTE: mientras no se haga la Fase 3, si se modifica este
-- biométrico desde la pantalla de Terminales, la aplicación vuelve a
-- poner num_serie = 1. Si pasa, volver a ejecutar el UPDATE.
-- (El aparato no pierde checadas: las guarda y las reenvía.)
-- ---------------------------------------------------------------------

-- DESHACER (si se necesita):
-- UPDATE config_biometricosn SET num_serie = '1' WHERE id_biometrico = :ID;


-- =====================================================================
-- ALTERNATIVA: alta directa por SQL (en lugar de PASO 1 + PASO 2)
-- Hace lo mismo que la pantalla de Terminales (las 2 tablas), pero con
-- el número de serie ya puesto en config_biometricosn.
-- Cambiar MUNICIPIO / UBICACION / DESCRIPCION (máx. 30 caracteres).
-- tabla: 'reportetj' si el municipio es Tijuana o Rosarito; si no 'reporte1'
-- (así lo decide la aplicación).
-- =====================================================================

-- 1) Confirmar que el id 229 y la IP no estén ocupados (no debe salir nada)
SELECT id_biometrico, ip_biometrico FROM config_biometricosn
 WHERE id_biometrico = 229 OR ip_biometrico = '192.9.52.3';

-- 2) Tabla actual (con el SN)
INSERT INTO config_biometricosn
       (id_biometrico, ip_biometrico, num_serie, municipio, ubicacion, status, descripcion, status_inc, tabla)
VALUES (229, '192.9.52.3', 'VGU6253300380', 'MUNICIPIO', 'UBICACION', 'I', 'DESCRIPCION', 'I', 'reporte1');

-- 3) Tabla anterior, igual que la aplicación (ahí num_serie queda en 1)
EXECUTE PROCEDURE insertar_biometrico_tabla_anterior
       (229, '192.9.52.3', 1, 'MUNICIPIO', 'UBICACION', 'I', 'DESCRIPCION', 'I', 'reporte1');

-- 4) Verificar
SELECT * FROM config_biometricosn WHERE id_biometrico = 229;

-- DESHACER:
-- DELETE FROM config_biometricosn WHERE id_biometrico = 229;
-- DELETE FROM config_biometricos  WHERE id_biometrico = 229;
