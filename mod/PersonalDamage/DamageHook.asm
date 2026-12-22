use64
pushfq
push rax
push r10
push r11

; EBX contains the damage selected by either branch, just before the original store.
cmp ebx, 1
jle original
cmp dword [rbp+0x100], 0
jle original
mov r11, @POLICY@
test dword [r11], @COMPANION_ONE@
jz leader
@MEMBER_HIT@
jmp cap

leader:
mov r11, @POLICY@
test dword [r11], @PERSONAL@
jz original
@LEADER_HIT@
cap:
mov ebx, 1

original:
pop r11
pop r10
pop rax
popfq
