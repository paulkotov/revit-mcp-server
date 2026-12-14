# Предложение: общий `Directory.Build.props` для C#-проектов

## Проблема

В решении два C#-проекта: `RevitConnector` и `RevitCommandDispatcher`. Их `.csproj` повторяют одни и те же настройки:

| Настройка | RevitConnector | RevitCommandDispatcher |
|---|---|---|
| `LangVersion` = `latest` | да | да |
| `PlatformTarget` = `x64` | да | да |
| `Configurations` = `Debug R22;Release R22` | да | да |
| `RevitVersion` = `2022`, `TargetFramework` = `net48` | да | да |
| `DefineConstants` += `REVIT2022_OR_GREATER` | да | да |
| `StartAction` / `StartProgram` / `StartArguments` (запуск Revit для отладки) | да | да |

Чем это плохо:

- **Поддержка новой версии Revit.** Чтобы добавить Revit 2023+, нужно одинаково править оба файла. Если пропустить одну строку, проекты соберутся под разные версии API.
- **Плавающие версии пакетов.** `Nice3point.Revit.Api.*` подключаются с версией `$(RevitVersion).*`. Без lock-файла на разных машинах и в разное время NuGet может подтянуть разные сборки пакета.

## Что такое `Directory.Build.props`

Это обычный файл MSBuild. При сборке каждого `.csproj` MSBuild ищет файл с таким именем: сначала в папке проекта, затем выше по дереву каталогов. Первый найденный файл автоматически подключается **в начало** проекта, вручную подключать его не нужно.

Если положить файл в корень репозитория, рядом с `revit-mcp-server.sln`, его настройки получат все C#-проекты решения.

Так же устроен соседний проект [revit-model-mcp](https://github.com/sharafutdinovdi/revit-model-mcp): он собирает 9 проектов под Revit 2022–2027, а общие настройки держит в одном `Directory.Build.props`.

## Предлагаемый файл

`Directory.Build.props` в корне репозитория:

```xml
<Project>
  <!-- Общее для всех C#-проектов -->
  <PropertyGroup>
    <LangVersion>latest</LangVersion>
    <PlatformTarget>x64</PlatformTarget>
    <Configurations>Debug R22;Release R22</Configurations>
    <RestorePackagesWithLockFile>true</RestorePackagesWithLockFile>
  </PropertyGroup>

  <!-- Версия Revit определяется конфигурацией -->
  <PropertyGroup Condition="$(Configuration.Contains('R22'))">
    <RevitVersion>2022</RevitVersion>
    <TargetFramework>net48</TargetFramework>
    <DefineConstants>$(DefineConstants);REVIT2022_OR_GREATER</DefineConstants>
  </PropertyGroup>

  <!-- F5 в Visual Studio запускает нужную версию Revit -->
  <PropertyGroup>
    <StartAction>Program</StartAction>
    <StartProgram>C:\Program Files\Autodesk\Revit $(RevitVersion)\Revit.exe</StartProgram>
    <StartArguments>/language ENG</StartArguments>
  </PropertyGroup>
</Project>
```

После этого общие строки удаляются из обоих `.csproj`. В каждом проекте остаётся только своё:

- **RevitConnector:** `RootNamespace`, `UseWindowsForms`/`UseWPF`, `OutputPath`, `GenerateAssemblyInfo`, ссылки на пакеты и на `RevitCommandDispatcher`, копирование `.addin`.
- **RevitCommandDispatcher:** `RootNamespace`, `UseWPF`, ссылки на пакеты.

## Добавление новой версии Revit

Когда понадобится Revit 2023, в `Directory.Build.props` добавляется один блок, и он сразу действует для обоих проектов:

```xml
<PropertyGroup Condition="$(Configuration.Contains('R23'))">
  <RevitVersion>2023</RevitVersion>
  <TargetFramework>net48</TargetFramework>
  <DefineConstants>$(DefineConstants);REVIT2022_OR_GREATER;REVIT2023_OR_GREATER</DefineConstants>
</PropertyGroup>
```

Новые конфигурации нужно также дописать в `Configurations` и в `revit-mcp-server.sln`.

## Чего пока не делать

**`TreatWarningsAsErrors`.** В revit-model-mcp эта настройка включена: например, вызов устаревшего API (`ElementId.IntegerValue` в Revit 2024+) у них не собирается. Нам её стоит включать только после того, как текущие предупреждения будут исправлены. Иначе сборка сразу сломается.

## Важно знать

- **Порядок подключения.** `.props` подключается до содержимого `.csproj`, поэтому проект может переопределить любую настройку из него. Для логики, которая должна выполняться после проекта (свои таргеты, проверки), есть парный файл `Directory.Build.targets`.
- **Только ближайший файл.** MSBuild подключает ближайший `Directory.Build.props` и выше по дереву не ищет. Если понадобится вложенный файл, он должен явно подключить родительский через `<Import>`.
- **Перезагрузка в Visual Studio.** После создания или изменения файла решение нужно перезагрузить: VS кэширует вычисленные свойства проектов.
- **Lock-файлы.** С `RestorePackagesWithLockFile` в каждом проекте появится `packages.lock.json`. Эти файлы нужно закоммитить.

## План

1. Создать `Directory.Build.props` в корне репозитория.
2. Удалить дублирующиеся свойства из обоих `.csproj`.
3. Собрать `Debug R22` и `Release R22`, проверить, что выходные файлы и путь `bin\Debug\2022\` у Connector не изменились.
4. Проверить запуск Revit по F5.
5. Закоммитить `packages.lock.json`.
6. Отдельной задачей: исправить предупреждения и включить `TreatWarningsAsErrors`.
