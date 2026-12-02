ROOT := ..
SHELL_OUT := target/shell
SUDO ?= sudo
INSTALL_PRIV := $(if $(filter 0,$(shell id -u)),,$(SUDO))

.PHONY: build dev install clean

build:
	dotnet publish $(ROOT)/launcher/VoltDsk.csproj -c Release -r linux-x64 --self-contained false -o $(SHELL_OUT)
	dotnet publish $(ROOT)/locker/VoltLck.csproj -c Release -r linux-x64 --self-contained false -o $(SHELL_OUT)
	dotnet publish $(ROOT)/filewave/Filewave.csproj -c Release -r linux-x64 --self-contained false -o $(SHELL_OUT)/filewave
	dotnet publish $(ROOT)/xcu/terminal/Voltrix.Terminal.csproj -c Release -r linux-x64 --self-contained false -o $(SHELL_OUT)/terminal
	dotnet publish $(ROOT)/settings/Voltrix.Settings.csproj -c Release -r linux-x64 --self-contained false -p:AllowMissingPrunePackageData=true -o $(SHELL_OUT)/settings
	cargo build --release

dev:
	VOLTRIX_SHELL="$$(realpath ../launcher/bin/Release/net8.0/VoltDsk)" ./target/release/voltrix-compositor --nested

install: build
	$(INSTALL_PRIV) install -Dm755 $(ROOT)/manager/vlt.hardware /usr/local/bin/vlt.hardware
	$(INSTALL_PRIV) install -Dm755 $(ROOT)/manager/start-desktop.sh /usr/local/bin/voltrix-session-start
	$(INSTALL_PRIV) install -Dm755 $(ROOT)/manager/vlt /usr/local/bin/vlt
	$(INSTALL_PRIV) install -Dm755 target/release/voltrix-compositor /usr/local/bin/voltrix-compositor
	$(INSTALL_PRIV) bash ./install-tree.sh "$(SHELL_OUT)" /usr/lib/voltrix
	$(INSTALL_PRIV) install -Dm644 share/wayland-sessions/voltrix.desktop /usr/share/wayland-sessions/voltrix.desktop

clean:
	cargo clean
	rm -rf $(SHELL_OUT)
