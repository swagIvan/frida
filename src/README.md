# Сборка Фриды для Windows x64

Исходный код приложения находится в FridayAssistant, а распаковщика — в PortableSetup. Для сборки нужен .NET SDK с поддержкой .NET 8 и WPF.

Для запуска в режиме разработки распакуйте Portable EXE соответствующей версии из GitHub Releases в отдельную папку. Скопируйте из неё каталоги model, voice, voice-natural, semantic и media-control в каталог проекта FridayAssistant, сохраняя файлы исходного кода из репозитория. Они содержат русскую речевую модель, голос, локальную модель E5 и их среды выполнения. Файлы пользовательских настроек для сборки не нужны.

Откройте FridayAssistant.csproj в Visual Studio или выполните dotnet build FridayAssistant/FridayAssistant.csproj -c Release. Для отдельного профиля создайте пустой файл portable.mode рядом с собранным FridayAssistant.exe.
