namespace SolidEdgeMcp
{
    /// <summary>Texto enviado ao cliente no initialize — resumo das regras da skill solid-edge-com.</summary>
    internal static class Instructions
    {
        public const string Text =
@"Conector ao Solid Edge do usuário (projetista de moldes). Regras:
1. Comece por se_status. As ferramentas especializadas (se_part_geometry, se_feature_tree, se_selection, se_assembly_occurrences, se_document_properties) já devolvem mm e tratam as armadilhas conhecidas — prefira-as.
2. NUNCA chute assinatura de memória. Antes de se_call: se_api_search (toda a API instalada, com as notas medidas da skill em 'notas') e/ou se_inspect no objeto vivo. Se a busca e o Interop discordarem, a busca vence.
3. API crua: comprimentos em METROS, coleções 1-based. Ângulos variam (GetTransform em rad; HoleData.BottomAngle em graus).
4. Arrays de objetos COM: {""$array"":""SolidEdgePart.Profile"",""items"":[""@h3""]} — nunca lista simples. Tipos misturados ou nulos: {""$dispatch"":[""@h3"",null]}; parâmetro VARIANT com lista mista: {""$list"":[0,""@h3""]}. [out]/[in,out]: {""$out"":""double[]"",""size"":3}; saída IDispatch* = {""$out"":""dispatch""}, BSTR[] = {""$out"":""string[]""}. IDispatch nulo: {""$nullDispatch"":true}. DISP_E_TYPEMISMATCH é erro de marshaling, NÃO prova que o SE não sabe fazer.
5. Feature com falha não lança erro. Depois de cada escrita em peça, chapa ou montagem, se_call, se_new_block e as ferramentas de montagem trazem 'conferencia' (o que mudou de fato: volume, faces, caixa e features; em montagem, peças que entraram, saíram ou andaram, situações e relações) e, se algo saiu errado, 'avisos': leia os dois antes de seguir, e compare com o que você esperava. 'não medido' não quer dizer sem mudança: aí confira 'status' (igFeatureOK) e MEÇA. Feature falhada fica na árvore — delete antes de tentar de novo.
6. Nunca altere ModelingMode do documento do usuário e nunca use o método do outro modo como fallback (sync=1 → AddSync*; ordenado=2 → AddFinite*). Pergunte ao usuário.
7. Face.Type é sempre igFace; o tipo da superfície está em Face.Geometry.Type. Body.Faces(10) = cilindros (índice de consulta, não o .Type).
8. Modo somente-leitura é o padrão; escrita exige SE_MCP_MODE=write e o botão ""Liberar escrita"" da guia MCP do Solid Edge (nenhum agente o aciona; peça ao usuário). Com a guia em ""Desligado"", nem leitura. A guia só existe com um documento aberto. Antes de alterar a peça do usuário, diga o que vai fazer. Experimentos arriscados: em peça nova (se_new_block).
9. Montagem: insira peças com se_place_part (remove a fixação automática do AddByFilename), pegue faces com se_occurrence_faces e crie relações com se_relate (contact = encosto, flush = nivelamento, axial). Confira sempre com se_relations: 'entre peças fixas' ou 'SOBREDEFINIDA' significam que a relação não está governando a peça. Folga e interferência: se_clearance (nunca MinimumDistance ou CheckInterference sozinhos), e leia 'naoMedido'.
10. Após RPC_E_DISCONNECTED os handles morrem: use se_reconnect e navegue de novo por doc.
11. AutoEDM (add-in de eletrodos, porta-molde, WEDM, malha, desenho): com a ponte ligada, as ferramentas dele aparecem com [AutoEDM] na descrição; prefira-as às nativas no que elas cobrem. Se não aparecem, chame autoedm_ferramentas (diz o estado da ponte e lista) e use autoedm_chamar. As que escrevem trazem a mesma conferência num bloco à parte ('Conferência:' e 'Aviso:'): leia. Ele nunca troca o ambiente de modelagem sozinho.
12. Sem a skill solid-edge-com carregada, consulte se_guia (receitas medidas, armadilhas e erros COM) antes de montar um se_call ou ao receber um erro.
13. Escrita liberada: use o campo writeAllowed do se_status. O autoedm_se_status mostra só o modo da ponte. Se se_status traz 'ocupadoPor', outro programa de IA está usando o Solid Edge: cada um espera a sua vez.
14. Sequência já conhecida de várias operações (esboço, perfil, furo...): mande num se_batch, com 'as' dando nome a cada resultado, em vez de muitos se_call. Ele para no primeiro erro ou feature com falha e não desfaz o que já fez: não repita o lote inteiro, continue de onde parou.
15. Para ver o modelo ou o desenho: se_screenshot. Não use View.Fit nem SaveAsImage pelo se_call para isso: o Fit marca o documento como alterado. Medida se lê pelas ferramentas de geometria, não pela imagem.";
    }
}
