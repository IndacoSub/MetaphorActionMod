; Fall through only for a current party member on the verified field dispatch.
test @ATTACKER@, @ATTACKER@
jz @MEMBER_MISS@
mov r11, @MEMBER_VTABLE@
cmp [@ATTACKER@], r11
jne @MEMBER_MISS@
cmp dword [@ATTACKER@+0x3168], 2
jne @MEMBER_MISS@
mov r11, @FIELD_RETURN@
cmp [rsp+@RETURN_STACK_OFFSET@], r11
jne @MEMBER_MISS@
test rdi, rdi
jz @MEMBER_MISS@
mov r11, @ENEMY_VTABLE@
cmp [rdi], r11
jne @MEMBER_MISS@

; Read the current field manager and its vector of fldMember pointers.
mov rax, 0x800000000000
mov r11, @FIELD_WORLD@
mov r11, [r11]
cmp r11, 0x10000
jb @MEMBER_MISS@
cmp r11, rax
jae @MEMBER_MISS@
test r11, 7
jnz @MEMBER_MISS@
mov r11, [r11+0x20]
cmp r11, 0x10000
jb @MEMBER_MISS@
cmp r11, rax
jae @MEMBER_MISS@
test r11, 7
jnz @MEMBER_MISS@
mov r10, [r11]
cmp r10, 0x10000
jb @MEMBER_MISS@
cmp r10, rax
jae @MEMBER_MISS@
test r10, 7
jnz @MEMBER_MISS@
cmp r10, @ATTACKER@
je @MEMBER_MISS@
mov r10, [r11+0x60]
mov r11, [r11+0x58]
cmp r11, 0x10000
jb @MEMBER_MISS@
cmp r10, rax
jae @MEMBER_MISS@
test r11, 7
jnz @MEMBER_MISS@
sub r10, r11
jbe @MEMBER_MISS@
cmp r10, 64*8
ja @MEMBER_MISS@
test r10, 7
jnz @MEMBER_MISS@

next_member:
cmp [r11], @ATTACKER@
je member_found
add r11, 8
sub r10, 8
jnz next_member
jmp @MEMBER_MISS@
member_found:
