use64

; Only the two earlier rejection branches reach this site. On arrival AL
; is zero for the field rule and nonzero for the active leader encounter.
@ENCOUNTER_CONTEXT@

mov r11, @FIELD_RULE_COUNTER@
cmp byte [rsp+0x18], 0
je record_original
mov r11, @LEADER_ACTION_41_COUNTER@

record_original:
mov rax, [rsp+0xF0]
mov [r11+8], rax
lock inc qword [r11]
original:
pop r11
pop r10
pop rdx
pop rax
popfq
