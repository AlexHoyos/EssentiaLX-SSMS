# EssentiaLX-SSMS (Etapa 1)

Add-On / Extensión VSIX para **SQL Server Management Studio 21+ (x64 / Visual Studio 2022 Shell)** enfocado en productividad para gestión y desarrollo de bases de datos.

## Módulos Incluidos

1. **Plantillas de "Generar Scripts" (`EssentiaLX.Core`, `EssentiaLX.Scripting`, `EssentiaLX.Vsix`)**: Guardado, carga, validación de objetos faltantes, CRUD e importación/exportación JSON en `%AppData%\EssentiaLX-SSMS\templates\`.
2. **Filtros y Condiciones en `INSERT` y `DELETE` (`EssentiaLX.Core`, `EssentiaLX.Scripting`)**: Constructor visual y cláusula `WHERE` libre en T-SQL por tabla, validación con conteo previo (`SELECT COUNT(1)`), streaming con `SqlDataReader`, manejo de `SET IDENTITY_INSERT`, tipos SQL Server y ordenamiento topológico por llaves foráneas.
3. **Zonas de Trabajo en Object Explorer (`EssentiaLX.Workspaces`, `EssentiaLX.Vsix`)**: Nodo raíz **"Zonas de trabajo"** por conexión de servidor, carpetas jerárquicas, objetos de múltiples bases de datos con resolución nativa por URN, y vinculación de archivos `.sql` desde el explorador o desde el editor activo.
4. **Navegación `Ctrl+Click` y Referencias de Variables (`EssentiaLX.Core`, `EssentiaLX.Editor`)**: Análisis AST con `Microsoft.SqlServer.TransactSql.ScriptDom` por lotes `GO`, salto con `Ctrl+Click` a la declaración de variables locales, variables tabla y parámetros de SP/funciones, más adornos estilo CodeLens con popup interactivo de referencias (Lectura/Escritura).

## Requisitos de Compilación

- **Visual Studio 2022** (17.10+) con las cargas de trabajo:
  - *Desarrollo de escritorio de .NET* (.NET Framework 4.8 Targeting Pack)
  - *Desarrollo de extensiones de Visual Studio*
- **SQL Server Management Studio 21** instalado (para referencias de integración con Object Explorer).

## Cómo Compilar e Instalar

1. Verifica la ruta de instalación de SSMS 21 en `Directory.Build.props` (`Ssms21InstallDir`). Por defecto apunta a:
   `C:\Program Files\Microsoft SQL Server Management Studio 21\Release\Common7\IDE\`
2. Abre `EssentiaLX-SSMS.sln` en Visual Studio 2022.
3. Selecciona la configuración `Debug | x64` o `Release | x64`.
4. Restaura paquetes NuGet y compila la solución (`Ctrl+Shift+B`).
5. Ejecuta el archivo `.vsix` generado en `src\EssentiaLX.Vsix\bin\x64\Release\EssentiaLX.Vsix.vsix` (requiere permisos de administrador por `AllUsers="true"` en SSMS 21).
6. Para ejecutar las pruebas unitarias: abre el *Explorador de pruebas* en Visual Studio o ejecuta `dotnet test tests\EssentiaLX.Core.Tests\EssentiaLX.Core.Tests.csproj`.

## Almacenamiento Local

Todos los datos se guardan en `%AppData%\EssentiaLX-SSMS\`:
- `settings.json`: Configuración de módulos y límites.
- `templates\*.json`: Plantillas de generación de scripts.
- `workspaces\<hash_servidor>.json`: Carpetas y Zonas de Trabajo por instancia.
- `logs\essentialx-YYYYMMDD.log`: Log rotativo diario.
