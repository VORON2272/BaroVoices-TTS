@echo off
title BaroVoices TTS Server
chcp 65001 >nul 2>nul
cd /d "%~dp0"

set "LANG=%~1"
if "%LANG%"=="" set "LANG=en"

if "%LANG%"=="ru" goto lang_ru
if "%LANG%"=="zh" goto lang_zh
goto lang_en

:lang_ru
set "MSG_TITLE=[TTS] Выберите действие"
set "MSG_OPT1=1 - Запуск Сервера (Процессор / По умолчанию)"
set "MSG_OPT2=2 - Запуск Сервера (Видеокарта NVIDIA)"
set "MSG_OPT3=3 - Установка/Починка (Скачивание Python)"
set "MSG_PROMPT=Введите 1, 2 или 3 и нажмите Enter: "
set "MSG_INVALID=Неверный ввод, выбран вариант 1."
set "MSG_STARTING=[TTS] Запуск Сервера..."
set "MSG_INST_MODE=[TTS] Выбор версии для установки"
set "MSG_INST_CPU=1 - Версия для процессора (Стандарт)"
set "MSG_INST_GPU=2 - Версия для видеокарты (Требуется NVIDIA CUDA)"
set "MSG_INST_PROMPT=Введите 1 или 2: "
set "MSG_PATH_TITLE=[TTS] Путь установки"
set "MSG_PATH_1=Куда установить Python и зависимости?"
set "MSG_PATH_2=Нажмите ENTER для стандартного пути (внутри папки мода)."
set "MSG_PATH_3=Пример другого пути: D:\TTS_Env"
set "MSG_PATH_PROMPT=Введите путь или нажмите ENTER: "
set "MSG_INIT=[TTS] Подготовка среды..."
set "MSG_INSTALL_UV=Установка пакетного менеджера uv..."
set "MSG_DL_PYTHON=Скачивание портативного Python 3.11..."
set "MSG_VENV=Создание изолированной среды Python в "
set "MSG_DL_GPU=Установка GPU PyTorch (CUDA)..."
set "MSG_DL_CPU=Установка CPU PyTorch..."
set "MSG_DONE=[TTS] Установка завершена! Запуск Сервера..."
set "MSG_NO_WRITE=[ВНИМАНИЕ] Нет прав на запись в папку мода (Program Files / защита Windows). Использую папку профиля: "
set "MSG_ERR_STEP=[ОШИБКА] Сбой на этапе установки! Подробности выше. Проверьте интернет/VPN и права записи."
set "MSG_ERR_PORT=[ВНИМАНИЕ] Порт 5000 уже занят! Закройте старое окно сервера или мешающую программу."
goto lang_done

:lang_zh
set "MSG_TITLE=[TTS] 选择操作"
set "MSG_OPT1=1 - 启动服务器 (CPU / 默认)"
set "MSG_OPT2=2 - 启动服务器 (NVIDIA GPU)"
set "MSG_OPT3=3 - 安装/修复环境 (下载Python)"
set "MSG_PROMPT=输入 1, 2 或 3 并按回车: "
set "MSG_INVALID=输入无效，默认为 1。"
set "MSG_STARTING=[TTS] 正在启动服务器..."
set "MSG_INST_MODE=[TTS] 安装模式"
set "MSG_INST_CPU=1 - CPU 版本 (标准)"
set "MSG_INST_GPU=2 - GPU 版本 (需要 NVIDIA CUDA)"
set "MSG_INST_PROMPT=输入 1 或 2: "
set "MSG_PATH_TITLE=[TTS] 安装路径设置"
set "MSG_PATH_1=你想在哪里安装 Python 及其依赖？"
set "MSG_PATH_2=按 ENTER 使用默认路径 (在模组文件夹内)。"
set "MSG_PATH_3=自定义路径示例：D:\TTS_Env"
set "MSG_PATH_PROMPT=输入路径或按 ENTER: "
set "MSG_INIT=[TTS] 正在初始化环境..."
set "MSG_INSTALL_UV=正在安装 uv 包管理器..."
set "MSG_DL_PYTHON=如果没有安装，正在下载便携版 Python 3.11..."
set "MSG_VENV=正在创建隔离的 Python 环境于 "
set "MSG_DL_GPU=正在安装 GPU PyTorch (CUDA)..."
set "MSG_DL_CPU=正在安装 CPU PyTorch..."
set "MSG_DONE=[TTS] 安装完成！正在启动服务器..."
set "MSG_NO_WRITE=[警告] 模组目录无写入权限，已自动改用本地目录: "
set "MSG_ERR_STEP=[错误] 安装步骤失败！请检查网络/VPN或磁盘写入权限。"
set "MSG_ERR_PORT=[警告] 端口 5000 已被占用！请关闭旧的服务器窗口或冲突软件。"
goto lang_done

:lang_en
set "MSG_TITLE=[TTS] Select Action"
set "MSG_OPT1=1 - Start Server (CPU / Default)"
set "MSG_OPT2=2 - Start Server (GPU NVIDIA)"
set "MSG_OPT3=3 - Install/Repair Environment (Downloads Python)"
set "MSG_PROMPT=Enter 1, 2, or 3 and press Enter: "
set "MSG_INVALID=Invalid input, defaulting to 1."
set "MSG_STARTING=[TTS] Starting Server..."
set "MSG_INST_MODE=[TTS] Installation Mode"
set "MSG_INST_CPU=1 - CPU Version (Standard)"
set "MSG_INST_GPU=2 - GPU Version (Requires NVIDIA CUDA)"
set "MSG_INST_PROMPT=Enter 1 or 2: "
set "MSG_PATH_TITLE=[TTS] Installation Path Setup"
set "MSG_PATH_1=Where do you want to install Python and dependencies?"
set "MSG_PATH_2=Press ENTER to use the default path (inside the mod folder)."
set "MSG_PATH_3=Example of custom path: D:\TTS_Env"
set "MSG_PATH_PROMPT=Enter path or press ENTER: "
set "MSG_INIT=[TTS] Initializing Environment..."
set "MSG_INSTALL_UV=Installing uv package manager..."
set "MSG_DL_PYTHON=Downloading portable Python 3.11 if not installed..."
set "MSG_VENV=Creating isolated Python environment at "
set "MSG_DL_GPU=Installing GPU PyTorch (CUDA)..."
set "MSG_DL_CPU=Installing CPU PyTorch..."
set "MSG_DONE=[TTS] Installation Complete! Starting Server..."
set "MSG_NO_WRITE=[WARN] No write access to mod folder. Switching install path to: "
set "MSG_ERR_STEP=[ERROR] Installation step failed! Check internet/VPN and folder permissions."
set "MSG_ERR_PORT=[WARN] Port 5000 is already in use! Close any existing server window or conflicting app."
goto lang_done

:lang_done

echo ==============================================
echo %MSG_TITLE%
echo ==============================================
echo %MSG_OPT1%
echo %MSG_OPT2%
echo %MSG_OPT3%
echo ==============================================
set /p mode="%MSG_PROMPT%"

if "%mode%"=="1" (
    set "DEVICE_ARG=cpu"
    goto run
)
if "%mode%"=="2" (
    set "DEVICE_ARG=gpu"
    goto run
)
if "%mode%"=="3" goto setup

echo %MSG_INVALID%
set "DEVICE_ARG=cpu"
goto run

:run
echo.
echo ==============================================
echo %MSG_STARTING%
echo ==============================================
set "PYTHONUTF8=1"
set "PYTHON_EXE="
set "SAVED_VENV="
if exist "venv_path.txt" set /p SAVED_VENV=<venv_path.txt
if defined SAVED_VENV set "SAVED_VENV=%SAVED_VENV:"=%"

if defined SAVED_VENV (
    if exist "%SAVED_VENV%\Scripts\python.exe" set "PYTHON_EXE=%SAVED_VENV%\Scripts\python.exe"
)
if not defined PYTHON_EXE (
    if exist ".venv\Scripts\python.exe" set "PYTHON_EXE=.venv\Scripts\python.exe"
)
if not defined PYTHON_EXE (
    if exist "%LOCALAPPDATA%\BaroVoicesTTS\.venv\Scripts\python.exe" set "PYTHON_EXE=%LOCALAPPDATA%\BaroVoicesTTS\.venv\Scripts\python.exe"
)
if not defined PYTHON_EXE set "PYTHON_EXE=python"

netstat -ano 2>nul | findstr ":5000 " | findstr "LISTENING" >nul 2>nul
if %errorlevel% equ 0 (
    echo.
    echo %MSG_ERR_PORT%
    echo.
)

"%PYTHON_EXE%" -c "import piper, requests, soundfile" 2>nul
if %errorlevel% neq 0 (
    echo [TTS] Проверка пакетов: установка piper-tts, requests, soundfile...
    "%PYTHON_EXE%" -m pip install piper-tts requests soundfile "pypinyin>=0.50.0"
)
"%PYTHON_EXE%" Server\silero_server.py %LANG% %DEVICE_ARG%
if %errorlevel% neq 0 pause
pause
exit

:setup
echo.
echo ==============================================
echo %MSG_INST_MODE%
echo ==============================================
echo %MSG_INST_CPU%
echo %MSG_INST_GPU%
set /p inst_mode="%MSG_INST_PROMPT%"

echo.
echo ==============================================
echo %MSG_PATH_TITLE%
echo ==============================================
echo %MSG_PATH_1%
echo %MSG_PATH_2%
echo %MSG_PATH_3%
set "custom_path="
set /p custom_path="%MSG_PATH_PROMPT%"
if defined custom_path set "custom_path=%custom_path:"=%"

if not defined custom_path goto path_default
if "%custom_path%"=="" goto path_default
if not exist "%custom_path%" mkdir "%custom_path%" 2>nul
set "VENV_DIR=%custom_path%\.venv"
goto path_ready

:path_default
set "VENV_DIR=%CD%\.venv"
echo test > "%CD%\.write_probe.tmp" 2>nul
if exist "%CD%\.write_probe.tmp" (
    del "%CD%\.write_probe.tmp" >nul 2>nul
) else (
    set "VENV_DIR=%LOCALAPPDATA%\BaroVoicesTTS\.venv"
    if not exist "%LOCALAPPDATA%\BaroVoicesTTS" mkdir "%LOCALAPPDATA%\BaroVoicesTTS" 2>nul
    echo %MSG_NO_WRITE%%VENV_DIR%
)

:path_ready
echo %VENV_DIR%> venv_path.txt 2>nul

echo.
echo ==============================================
echo %MSG_INIT%
echo ==============================================

set "PATH=%USERPROFILE%\.local\bin;%USERPROFILE%\.cargo\bin;%PATH%"
where uv >nul 2>nul
if %errorlevel% neq 0 (
    echo %MSG_INSTALL_UV%
    powershell -ExecutionPolicy ByPass -c "irm https://astral.sh/uv/install.ps1 | iex"
    if %errorlevel% neq 0 goto setup_failed
)

echo %MSG_DL_PYTHON%
uv python install 3.11
if %errorlevel% neq 0 goto setup_failed

echo %MSG_VENV%%VENV_DIR%...
uv venv --python 3.11 "%VENV_DIR%"
if %errorlevel% neq 0 goto setup_failed

if "%inst_mode%"=="2" goto dl_gpu
goto dl_cpu

:dl_gpu
echo %MSG_DL_GPU%
uv pip install --python "%VENV_DIR%" torch torchaudio --index-url https://download.pytorch.org/whl/cu118
if %errorlevel% neq 0 goto setup_failed
goto dl_done

:dl_cpu
echo %MSG_DL_CPU%
uv pip install --python "%VENV_DIR%" torch torchaudio --index-url https://download.pytorch.org/whl/cpu
if %errorlevel% neq 0 goto setup_failed
goto dl_done

:dl_done
uv pip install --python "%VENV_DIR%" soundfile flask omegaconf piper-tts requests g2pw unicode_rbnf sentence_stream "pypinyin>=0.50.0"
if %errorlevel% neq 0 goto setup_failed

if not exist "%VENV_DIR%\Scripts\python.exe" goto setup_failed

echo.
echo ==============================================
echo %MSG_DONE%
echo ==============================================
set "PYTHONUTF8=1"
set "SETUP_DEVICE=cpu"
if "%inst_mode%"=="2" set "SETUP_DEVICE=gpu"
"%VENV_DIR%\Scripts\python.exe" Server\silero_server.py %LANG% %SETUP_DEVICE%
pause
exit

:setup_failed
echo.
echo %MSG_ERR_STEP%
echo VENV_DIR=%VENV_DIR%
pause
exit /b 1
