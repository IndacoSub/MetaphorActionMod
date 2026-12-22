; RDI is the target and R14 is the attacker in the verified field routine.
test rdi, rdi
jz original
test r14, r14
jz original
cmp rdi, r14
je original
mov r11, @ENEMY_VTABLE@
cmp [rdi], r11
jne original

; Resolve the current leader on every hit so field transitions require no restart.
mov r11, @FIELD_WORLD@
mov r11, [r11]
cmp r11, 0x10000
jb original
test r11, r11
js original
test r11, 7
jnz original
mov r11, [r11+0x20]
cmp r11, 0x10000
jb original
test r11, r11
js original
test r11, 7
jnz original
cmp [r11], r14
jne original
