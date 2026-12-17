# Especificación de Proyecto: EssentiaLX-SSMS (Etapa 1)

| Atributo | Detalle |
| :--- | :--- |
| **Nombre del proyecto** | EssentiaLX-SSMS |
| **Tipo de software** | Add-On / Extensión VSIX para SQL Server Management Studio (SSMS) |
| **Versión del documento** | 1.0 — Especificación Funcional y Técnica (Etapa 1) |
| **Fecha** | 17 de diciembre de 2026 |
| **Plataforma objetivo** | SSMS 21+ (Visual Studio 2022 Shell, 64-bit) — *Con nota de compilación separada para SSMS 20 (32-bit)* |

---

## 1. Resumen Ejecutivo

**EssentiaLX-SSMS** es un add-on diseñado para optimizar el flujo de trabajo diario de desarrolladores de bases de datos y administradores (DBAs) dentro de SQL Server Management Studio. El proyecto nace con el objetivo de cerrar brechas de productividad recurrentes en SSMS relacionadas con la generación repetitiva y filtrada de scripts, la organización transversal de objetos de distintas bases de datos y la navegación inteligente dentro de código T-SQL.

### Alcance de la Etapa 1 (MVP)

Esta primera etapa comprende cuatro módulos principales completamente integrados en la interfaz nativa de SSMS:

1. **Plantillas de "Generar Scripts"**: Guardado, carga y reutilización de configuraciones completas de generación de scripts de base de datos.
2. **Filtros y Condiciones en Scripts `INSERT` y `DELETE`**: Capacidad de definir criterios `WHERE` por tabla al generar scripts de datos (`INSERT` / `DELETE`, solos o combinados con `DROP` / `CREATE`).
3. **Zonas de Trabajo en el Explorador de Objetos**: Carpeta virtual en el Object Explorer para agrupar objetos de una o múltiples bases de datos (preservando su comportamiento nativo) y archivos `.sql` en carpetas personalizadas.
4. **Navegación (`Ctrl+Click`) y Referencias de Variables en Scripts `.sql`**: Ir a la declaración mediante `Ctrl+Click` e indicadores de referencias en línea (estilo CodeLens de Visual Studio) para variables locales, variables tabla y parámetros de procedimientos almacenados y funciones.

### Fuera de Alcance (Etapa 1)

- Sincronización en la nube o repositorios remotos de plantillas y zonas de trabajo (en Etapa 1 la persistencia es local con soporte de exportación/importación manual).
- Refactorización automática de código T-SQL (renombrado masivo de variables o tablas).
- Navegación `Ctrl+Click` hacia definiciones de objetos de base de datos externos al script actual (tablas, vistas o procedimientos en el servidor).

---

## 2. Arquitectura Técnica y Stack Tecnológico

### Plataforma y Empaquetado

- **Objetivo principal (SSMS 21+)**: Extensión nativa `.vsix` compilada para arquitectura **x64 (`amd64`)** sobre el shell de Visual Studio 2022, configurando el manifiesto `source.extension.vsixmanifest` con `AllUsers="true"` y destino `Microsoft.VisualStudio.Ssms` versión `[21.0,)`.
- **Compatibilidad opcional (SSMS 20)**: Dado que SSMS 20 opera sobre Visual Studio 2019 Shell (32-bit), en caso de requerirse soporte se deberá mantener un proyecto de empaquetado VSIX independiente compartiendo las bibliotecas de dominio (`EssentiaLX.Core`).

### Stack y Librerías Clave

| Capa | Tecnología / API | Propósito |
| :--- | :--- | :--- |
| **Lenguaje y Framework** | C# / .NET Framework 4.8 (compatible con VS/SSMS Shell) | Lógica principal del VSPackage y componentes MEF |
| **Interfaz de Usuario** | WPF + `VsTheming` (`EnvironmentColors`) | Ventanas modales, diálogos y paneles adaptados a los temas Claro y Oscuro de SSMS |
| **Scripting y Metadatos** | `Microsoft.SqlServer.Management.Smo` (SMO) + `Microsoft.Data.SqlClient` | Generación de DDL, lectura de esquemas, dependencias FK y consulta paginada/streaming de filas filtradas |
| **Integración Object Explorer** | `Microsoft.SqlServer.Management.UI.VSIntegration.ObjectExplorer` (`IObjectExplorerService`, `INodeInformation`) | Inyección del nodo "Zonas de trabajo", clonación/proxy de nodos nativos y menús contextuales |
| **Análisis Léxico y AST T-SQL** | `Microsoft.SqlServer.TransactSql.ScriptDom` (`TSql160Parser` / `TSql170Parser`) | Parseo exacto de T-SQL sin expresiones regulares frágiles, respetando lotes `GO`, comentarios y cadenas |
| **Extensión del Editor SQL** | Visual Studio Editor MEF (`IWpfTextViewCreationListener`, `IMouseProcessorProvider`, `ITaggerProvider`, `IAdornmentLayer`) | Detección de `Ctrl+Click`, subrayado al pasar el cursor y adornos de conteo de referencias estilo CodeLens |
| **Persistencia Local** | Archivos JSON (`System.Text.Json`) en `%AppData%\EssentiaLX-SSMS\` | Almacenamiento de plantillas, zonas de trabajo y preferencias del usuario |

### Estructura Modular de la Solución

- `EssentiaLX.Core`: Modelos de dominio, serialización JSON, motor de filtros y análisis AST con ScriptDom (sin dependencia de la UI de SSMS, 100% testeable de forma unitaria).
- `EssentiaLX.Scripting`: Motor de plantillas, integrador SMO para DDL y generador personalizado de `INSERT` / `DELETE` con filtros `WHERE`.
- `EssentiaLX.Workspaces`: Gestor de jerarquías de Zonas de Trabajo, resolución multi-base de datos y proveedor de nodos para Object Explorer.
- `EssentiaLX.Editor`: Extensiones MEF para el editor `.sql` (`Ctrl+Click`, adornos de referencias y ventana emergente de navegación).
- `EssentiaLX.Vsix`: Punto de entrada `AsyncPackage`, comandos de menú, ventanas WPF y empaquetado VSIX.

---

## 3. Especificación Funcional

### 3.1 Módulo 1: Plantillas de "Generar Scripts"

Permite al usuario guardar, administrar y reutilizar configuraciones completas de generación de scripts sobre una base de datos, evitando repetir manualmente la selección de objetos y opciones avanzadas en tareas recurrentes de despliegue o respaldo.

#### Requisitos Funcionales

| ID | Requisito | Descripción |
| :--- | :--- | :--- |
| **RF-01** | **Acceso integrado** | Agregar la opción **"EssentiaLX: Generar Scripts con Plantillas..."** en el menú contextual de cualquier base de datos en el Object Explorer (junto a *Tareas > Generar scripts...*), así como en la barra de herramientas del add-on. |
| **RF-02** | **Guardado de plantilla** | Al finalizar o durante la configuración del asistente de generación de scripts, el usuario podrá guardar la configuración actual como una plantilla con **Nombre**, **Descripción** y **Alcance** (Global o asociada a una base de datos específica). |
| **RF-03** | **Parámetros almacenados** | Cada plantilla debe persistir: lista de objetos seleccionados (por esquema, nombre y tipo: tablas, vistas, procedimientos, funciones, triggers, tipos), opciones de scripting (solo esquema, solo datos, esquema y datos; `DROP` y `CREATE`; `IF EXISTS`; índices; llaves foráneas; triggers; permisos; `USE [Database]`; `SET ANSI_NULLS` / `QUOTED_IDENTIFIER`), filtros de datos del Módulo 2, codificación (UTF-8, UTF-16) y destino de salida (nueva pestaña de consulta, archivo único o un archivo por objeto). |
| **RF-04** | **Carga y validación** | Al seleccionar una plantilla guardada sobre una base de datos, el asistente preseleccionará automáticamente todos los objetos y opciones configuradas. Si algún objeto definido en la plantilla no existe en la base de datos destino, se mostrará una advertencia no bloqueante listando los objetos faltantes. |
| **RF-05** | **Administración CRUD e intercambio** | Proveer un administrador de plantillas para crear, editar, duplicar, renombrar, eliminar, **exportar** e **importar** plantillas en formato `.json` para compartirlas entre miembros del equipo. |

#### Esquema de Persistencia de Plantilla (JSON)

```json
{
  "schemaVersion": "1.0",
  "id": "tpl-empleados-cierre-2026",
  "name": "Despliegue Empleados Recientes",
  "description": "Genera DROP, CREATE e INSERT filtrado de la tabla Empleados",
  "targetDatabaseHint": "ERP_Nomina",
  "createdAt": "2026-12-17T01:30:00Z",
  "updatedAt": "2026-12-17T01:30:00Z",
  "scriptingOptions": {
    "scriptDrop": true,
    "scriptCreate": true,
    "scriptDataMode": "Insert",
    "includeIfNotExists": true,
    "scriptIndexes": true,
    "scriptForeignKeys": true,
    "scriptTriggers": false,
    "includeIdentityInsert": true,
    "batchSeparator": "GO",
    "rowsPerBatch": 1000,
    "outputTarget": "NewQueryWindow",
    "encoding": "UTF-8"
  },
  "objects": [
    {
      "schema": "dbo",
      "name": "Empleados",
      "objectType": "Table",
      "dataFilter": {
        "enabled": true,
        "mode": "Builder",
        "conditions": [
          {
            "column": "FechaAlta",
            "operator": ">",
            "value": "2026-12-01",
            "logicalConnector": "AND"
          }
        ],
        "rawWhereClause": "FechaAlta > '2026-12-01'"
      }
    }
  ]
}
```

---

### 3.2 Módulo 2: Generación de Scripts `INSERT` y `DELETE` con Condiciones y Filtros

Extiende el generador de scripts para permitir acotar qué registros se incluyen al generar sentencias DML (`INSERT` y `DELETE`), tanto de forma independiente como combinadas con sentencias DDL (`DROP` / `CREATE`).

#### Caso de Uso de Referencia

Un usuario selecciona la tabla `dbo.Empleados` y solicita un script de **`DROP` + `CREATE` + `INSERT`** (o **`DELETE` + `INSERT`**) aplicando la condición `FechaAlta > '2026-12-01'`. El add-on genera primero el bloque DDL o el `DELETE` filtrado, seguido únicamente de los `INSERT` correspondientes a los empleados cuya `FechaAlta` sea posterior al 1 de diciembre de 2026.

#### Requisitos Funcionales

| ID | Requisito | Descripción |
| :--- | :--- | :--- |
| **RF-06** | **Operaciones DML soportadas** | Permitir seleccionar generación de: **Solo `INSERT`**, **Solo `DELETE`**, **`DELETE` seguido de `INSERT`** (idempotente para el subconjunto filtrado), o **`DROP` + `CREATE` + `INSERT`** (recreación de tabla cargando únicamente el subconjunto filtrado). |
| **RF-07** | **Constructor visual de filtros** | Para cada tabla seleccionada, ofrecer un editor visual de condiciones con: selector de columna (cargado desde metadatos de la tabla con su tipo de dato), operador (`=`, `<>`, `>`, `>=`, `<`, `<=`, `LIKE`, `IN`, `BETWEEN`, `IS NULL`, `IS NOT NULL`), valor y conector lógico (`AND` / `OR`). |
| **RF-08** | **Editor `WHERE` en T-SQL libre** | Permitir alternar entre el constructor visual y un cuadro de texto T-SQL libre para condiciones complejas (subconsultas, funciones como `YEAR(FechaAlta) = 2026`, múltiples paréntesis, etc.). |
| **RF-09** | **Validación y vista previa** | Incluir un botón **"Validar y Contar"** que ejecute `SELECT COUNT(1) FROM [Esquema].[Tabla] WHERE <condición>` (con timeout configurable y lectura sin bloqueo opcional `WITH (NOLOCK)`), mostrando el número exacto de registros que se exportarán y detectando errores de sintaxis antes de generar el script. |
| **RF-10** | **Serialización segura de datos T-SQL** | Formatear correctamente todos los tipos de SQL Server: cadenas Unicode (`N'...'` con escape de comillas simples `''`), fechas en formato ISO-8601 seguro (`CAST(N'2026-12-05T00:00:00.000' AS DATETIME)` o `DATETIME2`), `UNIQUEIDENTIFIER`, `VARBINARY` (`0x...`), `BIT`, `DECIMAL`/`NUMERIC` con punto decimal invariante, `XML`, `NULL`, y exclusión automática de columnas calculadas (`computed`) y `ROWVERSION`/`TIMESTAMP`. |
| **RF-11** | **Integridad referencial e `IDENTITY`** | Si la tabla posee columna `IDENTITY`, envolver los `INSERT` en `SET IDENTITY_INSERT [Esquema].[Tabla] ON/OFF`. Al generar scripts de múltiples tablas, ordenar automáticamente los `INSERT` en orden topológico (tablas padre antes que hijas) y los `DELETE` / `DROP` en orden inverso, insertando separadores `GO` cada *N* filas configurables. |

#### Ejemplo de Salida Generada (`DROP` + `CREATE` + `INSERT` Filtrado)

```sql
-- Generado por EssentiaLX-SSMS
-- Tabla: [dbo].[Empleados] | Filtro aplicado: FechaAlta > '2026-12-01'
IF OBJECT_ID(N'[dbo].[Empleados]', N'U') IS NOT NULL
    DROP TABLE [dbo].[Empleados];
GO

CREATE TABLE [dbo].[Empleados] (
    [EmpleadoId] INT IDENTITY(1,1) NOT NULL PRIMARY KEY,
    [Nombre] NVARCHAR(120) NOT NULL,
    [FechaAlta] DATE NOT NULL,
    [Activo] BIT NOT NULL
);
GO

SET IDENTITY_INSERT [dbo].[Empleados] ON;
GO
INSERT INTO [dbo].[Empleados] ([EmpleadoId], [Nombre], [FechaAlta], [Activo])
VALUES (1042, N'Ana Martínez', CAST(N'2026-12-03' AS DATE), 1);
INSERT INTO [dbo].[Empleados] ([EmpleadoId], [Nombre], [FechaAlta], [Activo])
VALUES (1043, N'Carlos López', CAST(N'2026-12-10' AS DATE), 1);
GO
SET IDENTITY_INSERT [dbo].[Empleados] OFF;
GO
```

---

### 3.3 Módulo 3: Zonas de Trabajo (Workspaces) en el Explorador de Objetos

Introduce una carpeta virtual **"Zonas de trabajo"** dentro del árbol del Object Explorer para organizar en un solo lugar los objetos de base de datos y scripts `.sql` relevantes para una tarea, módulo o proyecto, sin importar a qué base de datos pertenezcan dentro de la conexión activa.

#### Requisitos Funcionales

| ID | Requisito | Descripción |
| :--- | :--- | :--- |
| **RF-12** | **Nodo raíz en Object Explorer** | Al conectarse a una instancia de SQL Server, inyectar una carpeta llamada **"Zonas de trabajo"** en el árbol del Explorador de Objetos (a nivel de instancia/servidor, al mismo nivel que *Bases de datos*, *Seguridad*, etc.) para que pueda agrupar objetos de cualquier base de datos accesible con esa conexión. |
| **RF-13** | **Gestión de zonas y carpetas** | Permitir crear múltiples Zonas de Trabajo con nombre propio y organizarlas jerárquicamente en **carpetas y subcarpetas** desde el Explorador de Objetos (Crear carpeta, Crear zona de trabajo, Renombrar, Mover, Eliminar). |
| **RF-14** | **Soporte multi-base de datos** | Una misma Zona de Trabajo puede contener objetos provenientes de diferentes bases de datos de la conexión actual (por ejemplo, `DB_Ventas.dbo.Pedidos` y `DB_Inventario.dbo.sp_ActualizarStock`), mostrando una etiqueta discreta con el nombre de la base de datos de origen (p. ej. `dbo.Pedidos [DB_Ventas]`) o agrupando visualmente según preferencia del usuario. |
| **RF-15** | **Fidelidad nativa de los objetos** | Los objetos agregados a una Zona de Trabajo **deben mostrarse y comportarse exactamente igual que en el Explorador de Objetos original**: mismo ícono nativo, expansión de subnodos (Columnas, Claves, Restricciones, Triggers, Índices, Parámetros) y menú contextual nativo completo de SSMS (*Select Top 1000 Rows*, *Edit Top 200 Rows*, *Design*, *Script as...*, *Modify*, *Execute*, etc.), añadiendo únicamente la opción adicional **"Quitar de zona de trabajo"**. |
| **RF-16** | **Alta desde menú contextual de objeto** | Al dar clic derecho sobre cualquier objeto de base de datos (Tabla, Vista, Procedimiento Almacenado, Función, Trigger, Secuencia, Tipo) en el Object Explorer, mostrar la opción **"Agregar a zona de trabajo"** con un submenú que liste las zonas existentes (respetando carpetas) y una acción directa **"+ Nueva zona de trabajo..."**. |
| **RF-17** | **Alta desde menú contextual de la Zona de Trabajo** | Al dar clic derecho sobre una carpeta de Zona de Trabajo, mostrar las opciones: **"Agregar objeto..."** (abre un buscador rápido con filtro por base de datos, tipo de objeto y nombre para agregar uno o varios objetos) y **"Agregar script..."** (permite vincular uno o varios archivos `.sql` desde el sistema de archivos o crear un nuevo archivo `.sql`). |
| **RF-18** | **Alta desde archivo `.sql` abierto** | Cuando el usuario tenga abierto un archivo script (`.sql`) en el editor de consultas, al dar clic derecho sobre el área del editor o sobre la pestaña del archivo, mostrar la opción **"Agregar a zona de trabajo"** para vincular la ruta de ese script a la zona elegida. Si el script aún no está guardado en disco, el add-on solicitará guardarlo primero. |
| **RF-19** | **Apertura y sincronización de estado** | Hacer doble clic en un script `.sql` dentro de la Zona de Trabajo lo abrirá en una pestaña del editor de SSMS usando la conexión actual. Si un objeto de base de datos o un archivo `.sql` ya no existe o el usuario perdió permisos, se mostrará con un ícono de advertencia y opciones para **Reubicar** o **Quitar**. |

#### Estrategia de Implementación para Fidelidad Nativa en Object Explorer

Para que los nodos dentro de "Zonas de trabajo" conserven los subnodos y el menú contextual nativo de SSMS, el proveedor de nodos del add-on creará nodos proxy vinculados al `URN` (Uniform Resource Name) real del objeto en el servidor (`Server[@Name='...']/Database[@Name='...']/Table[@Name='...' and @Schema='...']`) y delegará la expansión de hijos y la resolución de comandos contextuales al `IObjectExplorerService` y a las fábricas de nodos internas de SSMS, inyectando únicamente el comando adicional **"Quitar de zona de trabajo"** al menú contextual del nodo proxy.

#### Esquema de Persistencia de Zonas de Trabajo (JSON)

```json
{
  "schemaVersion": "1.0",
  "serverKey": "SQL-PROD-01\\INSTANCIA1",
  "folders": [
    {
      "id": "fld-erp",
      "name": "Módulo Nómina",
      "parentFolderId": null
    }
  ],
  "workspaces": [
    {
      "id": "ws-cierre-mensual",
      "name": "Cierre Mensual",
      "folderId": "fld-erp",
      "items": [
        {
          "itemType": "DatabaseObject",
          "database": "ERP_Nomina",
          "schema": "dbo",
          "name": "Empleados",
          "objectType": "Table",
          "urn": "Server[@Name='SQL-PROD-01\\INSTANCIA1']/Database[@Name='ERP_Nomina']/Table[@Name='Empleados' and @Schema='dbo']"
        },
        {
          "itemType": "DatabaseObject",
          "database": "ERP_Contabilidad",
          "schema": "dbo",
          "name": "sp_GenerarPolizaNomina",
          "objectType": "StoredProcedure",
          "urn": "Server[@Name='SQL-PROD-01\\INSTANCIA1']/Database[@Name='ERP_Contabilidad']/StoredProcedure[@Name='sp_GenerarPolizaNomina' and @Schema='dbo']"
        },
        {
          "itemType": "SqlScript",
          "displayName": "validacion_cierre.sql",
          "filePath": "C:\\Proyectos\\Nomina\\Scripts\\validacion_cierre.sql"
        }
      ]
    }
  ]
}
```

---

### 3.4 Módulo 4: Navegación (`Ctrl+Click`) y Referencias de Variables en Scripts `.sql`

Mejora la experiencia de lectura y depuración de scripts T-SQL incorporando navegación instantánea a la declaración de variables e indicadores visuales de referencias estilo Visual Studio (CodeLens).

#### Requisitos Funcionales

| ID | Requisito | Descripción |
| :--- | :--- | :--- |
| **RF-20** | **Motor de análisis AST con ScriptDom** | Analizar el documento `.sql` activo en segundo plano utilizando `Microsoft.SqlServer.TransactSql.ScriptDom` con *debounce* (p. ej. 250–350 ms tras dejar de escribir), evitando bloquear el hilo de interfaz. |
| **RF-21** | **Elementos reconocidos** | Identificar declaraciones y usos de: variables escalares locales (`DECLARE @Fecha DATE`), variables tipo tabla (`DECLARE @Resultados TABLE (...)`), parámetros de procedimientos almacenados (`CREATE/ALTER PROCEDURE ... @Param INT`), y parámetros de funciones escalares y con valores de tabla (`CREATE/ALTER FUNCTION ... @Param INT`). |
| **RF-22** | **Navegación `Ctrl+Click` a declaración** | Al mantener presionada la tecla `Ctrl` y pasar el cursor sobre cualquier referencia a una variable o parámetro, subrayar el identificador, cambiar el cursor a puntero de enlace y mostrar un *Quick Info* con el tipo de dato y valor por defecto de la declaración. Al hacer clic (`Ctrl+Click`), desplazar el editor y posicionar el cursor exactamente en la declaración de dicha variable, resaltándola brevemente. |
| **RF-23** | **Indicador de referencias en línea (estilo CodeLens)** | Mostrar un adorno discreto encima de cada línea de declaración de variable o parámetro indicando el conteo de referencias en el script (p. ej. `4 referencias` o `0 referencias` en color atenuado para detectar variables sin uso). Si una misma línea declara múltiples variables (`DECLARE @A INT, @B INT`), agrupar o mostrar el indicador por variable de forma clara. |
| **RF-24** | **Popup interactivo de referencias** | Al hacer clic sobre el indicador `N referencias`, abrir una ventana emergente flotante (anclada al adorno) con la lista de todas las ocurrencias: número de línea, clasificación del uso (**Asignación/Escritura** como `SET`, `SELECT @v =`, `OUTPUT` vs. **Lectura**), y fragmento de código de la línea. Hacer clic en cualquier ítem navegará directamente a esa línea y columna. |
| **RF-25** | **Reglas de alcance (Scope) y precisión** | Respetar estrictamente los límites de lote separados por `GO` (una variable `@Id` declarada en el lote 1 no debe enlazarse con otra `@Id` declarada en el lote 2), aplicar comparación insensible a mayúsculas/minúsculas (estándar T-SQL), ignorar variables globales del sistema (`@@ROWCOUNT`, `@@ERROR`, `@@TRANCOUNT`), y excluir texto dentro de comentarios (`--`, `/* */`) y literales de cadena (`'@variable'`). |

#### Consideraciones de Tolerancia a Errores de Sintaxis

Mientras el usuario edita un script, es común que el código tenga errores temporales de sintaxis. Si `ScriptDom` reporta errores de parseo que impidan construir un AST completo:
- El motor mantendrá el último mapa de símbolos válido para los lotes intactos (parseo independiente por lote dividido por `GO`).
- Para el lote con error activo, podrá aplicar un analizador léxico de respaldo basado en el *token stream* de `ScriptDom` (`TSqlParserToken`) para no perder de golpe la navegación ni las referencias durante la escritura.

---

## 4. Requisitos No Funcionales

| Categoría | Requisito | Criterio Objetivo |
| :--- | :--- | :--- |
| **Rendimiento (Editor)** | Parseo AST en scripts medianos/grandes | Análisis completado en `< 150 ms` para scripts de hasta 5,000 líneas en hilo en segundo plano; desactivación automática configurable en archivos `> 50,000` líneas. |
| **Rendimiento (Scripting)** | Generación de `INSERT`/`DELETE` con gran volumen | Uso de `SqlDataReader` en modo *streaming* y escritura en búfer hacia disco/ventana para evitar picos de memoria en tablas con decenas de miles de registros filtrados. |
| **Estabilidad y Aislamiento** | Protección del proceso host de SSMS | Todas las operaciones de red, E/S y eventos de UI deben estar envueltas en manejo defensivo de excepciones con registro en archivo de log local (`%AppData%\EssentiaLX-SSMS\logs\`), garantizando que ningún fallo del add-on cierre SSMS. |
| **Usabilidad y Temas** | Integración visual nativa | Uso exclusivo de recursos de color de Visual Studio/SSMS para soportar sin artefactos los temas Claro, Oscuro y Azul de SSMS 21+. |
| **Seguridad** | Manejo de credenciales | EssentiaLX-SSMS reutilizará únicamente las conexiones activas gestionadas por SSMS; **nunca** almacenará contraseñas ni cadenas de conexión con secretos en archivos JSON de plantillas o zonas de trabajo. |
| **Configurabilidad** | Panel de opciones | Incluir una página bajo *Herramientas > Opciones > EssentiaLX-SSMS* para activar/desactivar cada módulo de forma independiente (p. ej. ocultar indicadores de referencias si el usuario solo desea `Ctrl+Click`). |

---

## 5. Modelo de Almacenamiento Local

Todos los datos de configuración y persistencia se almacenarán en el perfil local del usuario bajo `%AppData%\EssentiaLX-SSMS\`:

| Ruta relativa | Contenido |
| :--- | :--- |
| `settings.json` | Preferencias globales (módulos habilitados, filas por lote `GO`, tamaño máximo de archivo para análisis AST, atajos). |
| `templates\*.json` | Un archivo JSON por cada plantilla de "Generar Scripts" guardada, facilitando respaldos e intercambio. |
| `workspaces\<hash_servidor>.json` | Definición de carpetas, Zonas de Trabajo, objetos referenciados y scripts `.sql` por instancia de SQL Server. |
| `logs\essentialx-YYYYMMDD.log` | Registro rotativo de diagnóstico y errores para soporte técnico. |

---

## 6. Criterios de Aceptación y Matriz de Pruebas

| Módulo | Escenario de Prueba | Resultado Esperado |
| :--- | :--- | :--- |
| **Módulo 1 (Plantillas)** | Guardar una plantilla con 5 objetos, opciones `DROP + CREATE + INSERT` y filtros; cerrar y reabrir SSMS; aplicar la plantilla sobre la base de datos. | El asistente restaura exactamente los 5 objetos, todas las opciones avanzadas y los filtros asociados. |
| **Módulo 1 (Plantillas)** | Aplicar una plantilla que referencia una tabla eliminada recientemente. | Se muestra advertencia listando la tabla faltante y se permite continuar con los objetos restantes. |
| **Módulo 2 (Filtros)** | Generar script `DROP` + `CREATE` + `INSERT` de `dbo.Empleados` con filtro `FechaAlta > '2026-12-01'`. | El script contiene el `DROP`/`CREATE`, `SET IDENTITY_INSERT` (si aplica) y únicamente los `INSERT` de registros que cumplen la condición, coincidiendo con el conteo previo. |
| **Módulo 2 (Filtros)** | Generar script `DELETE` de `dbo.Empleados` con filtro `FechaAlta > '2026-12-01'`. | El script genera la sentencia `DELETE FROM [dbo].[Empleados] WHERE FechaAlta > '2026-12-01';` (o `DELETE` por clave primaria si el usuario elige modo fila por fila). |
| **Módulo 3 (Zonas de Trabajo)** | Crear carpeta "Proyecto X", crear zona "Módulo Ventas", agregar una tabla de `DB_A`, un procedimiento de `DB_B` y un archivo `.sql` abierto mediante clic derecho. | Los tres elementos aparecen dentro de "Módulo Ventas"; la tabla y el SP muestran su menú contextual nativo de SSMS y subnodos; el `.sql` se abre con doble clic. |
| **Módulo 3 (Zonas de Trabajo)** | Usar clic derecho en la Zona de Trabajo > "Agregar objeto" y "Agregar script". | Ambos diálogos permiten seleccionar e incorporar los elementos y persisten tras reiniciar SSMS. |
| **Módulo 4 (Variables)** | En un SP con parámetro `@FechaInicio` y variable local `@Total`, hacer `Ctrl+Click` sobre `@FechaInicio` en la línea 85. | El editor salta inmediatamente a la declaración de `@FechaInicio` en la cabecera del procedimiento. |
| **Módulo 4 (Referencias)** | Abrir un script con dos lotes separados por `GO` que declaran `@Id` cada uno, además de un comentario `-- @Id`. | Cada declaración de `@Id` muestra únicamente el conteo de referencias dentro de su propio lote, ignorando el comentario; al hacer clic se despliega la lista navegable de líneas. |

---

## 7. Hoja de Ruta de Implementación (Etapa 1)

| Fase | Entregables Principales |
| :--- | :--- |
| **Fase 1: Base VSIX e Infraestructura** | Solución VSIX para SSMS 21+ (x64), carga asíncrona `AsyncPackage`, sistema de logging, persistencia JSON en `%AppData%` y panel de *Herramientas > Opciones*. |
| **Fase 2: Motor de Scripting con Filtros y Plantillas (Módulos 1 y 2)** | Asistente WPF de generación de scripts, integración SMO para DDL, motor streaming de `INSERT`/`DELETE` filtrados, constructor visual + `WHERE` libre, y gestor CRUD de plantillas con importación/exportación. |
| **Fase 3: Zonas de Trabajo en Object Explorer (Módulo 3)** | Integración con `IObjectExplorerService`, carpeta raíz "Zonas de trabajo", jerarquía de carpetas, nodos proxy con menús nativos, diálogos de "Agregar objeto" / "Agregar script" e integración con pestañas `.sql`. |
| **Fase 4: Navegación y Referencias T-SQL (Módulo 4)** | Motor AST con `ScriptDom` por lotes `GO`, procesador `Ctrl+Click` con subrayado/tooltip, adornos de conteo de referencias estilo CodeLens y popup interactivo de navegación. |
| **Fase 5: Estabilización y Empaquetado** | Pruebas de integración en SSMS 21+, verificación de temas Claro/Oscuro, pruebas de carga en scripts grandes y generación del instalador `.vsix` final de la versión 1.0. |
