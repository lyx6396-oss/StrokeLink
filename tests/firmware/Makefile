# Run from Linux or WSL with: make -C tests/firmware check
CORE := ../../AP_Control_3Terminal/Core
SANITIZE ?= -fsanitize=undefined -fno-sanitize-recover=all

.PHONY: check
check:
	@set -e; test_bin=$$(mktemp); trap 'rm -f "$$test_bin"' EXIT; \
	$(CC) -std=c11 -O2 -Wall -Wextra -fno-strict-aliasing \
	  $(SANITIZE) -I. -I$(CORE)/Inc -I$(CORE)/Src test_control.c -o "$$test_bin"; \
	"$$test_bin"
