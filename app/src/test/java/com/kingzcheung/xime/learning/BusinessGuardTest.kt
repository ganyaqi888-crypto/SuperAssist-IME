package com.kingzcheung.xime.learning
import org.junit.Assert.*
import org.junit.Test

class BusinessGuardTest {
    @Test fun bothDirections() {
        for (case in """单句去否定|我们不能接受这个价格。|We cannot accept this price.|我们能接受这个价格。|We can accept this price.
单句去否定|这份报价不含运费。|This quote does not include shipping.|这份报价包含运费。|This quote includes shipping.
单句去否定|我们不会提前发货。|We won't ship early.|我们会提前发货。|We will ship early.
单句去否定|没有收到定金。|We have not received the deposit.|已收到定金。|We have received the deposit.
单句去否定|请不要取消订单。|Please do not cancel the order.|请取消订单。|Please cancel the order.
单句去否定|这个订单无法退款。|This order cannot be refunded.|这个订单可以退款。|This order can be refunded.
单句去否定|严禁拆封。|Do not open the package.|可以拆封。|You may open the package.
单句去否定|我们不支持货到付款。|We do not support cash on delivery.|我们支持货到付款。|We support cash on delivery.
口语与时态|定金还没到账。|The deposit hasn't arrived yet.|定金已经到账。|The deposit has arrived.
口语与时态|我不建议换供应商。|I don't recommend changing suppliers.|我建议换供应商。|I recommend changing suppliers.
口语与时态|样品尚未确认。|The sample has not been approved yet.|样品已经确认。|The sample has been approved.
口语与时态|不包邮。|Shipping is not included.|包邮。|Shipping is included.
口语与时态|还没发货。|It hasn't shipped yet.|已经发货。|It has shipped.
口语与时态|我不想退货。|I don't want to return the goods.|我想退货。|I want to return the goods.
口语与时态|我从未答应降价。|I never agreed to lower the price.|我答应了降价。|I agreed to lower the price.
口语与时态|这批货暂不发往美国。|This batch will not be shipped to the US for now.|这批货会发往美国。|This batch will be shipped to the US.
凭空加否定|可以安排生产。|We can start production.|不能安排生产。|We cannot start production.
凭空加否定|我们接受分期付款。|We accept payments in installments.|我们不接受分期付款。|We don't accept payments in installments.
凭空加否定|价格已含税。|The price includes tax.|价格不含税。|The price excludes tax.
凭空加否定|客户同意延期。|The customer agreed to the extension.|客户没有同意延期。|The customer did not agree to the extension.
凭空加否定|可以先寄样品。|We can send samples first.|不能先寄样品。|We cannot send samples first.
凭空加否定|我已经签了合同。|I have signed the contract.|我还没签合同。|I haven't signed the contract.
凭空加否定|请现在付款。|Please pay now.|请不要现在付款。|Please don't pay now.
凭空加否定|库存充足。|Stock is sufficient.|库存不足。|Stock is insufficient.
否定位置对调|报价含税，不含运费。|The quote includes tax but excludes freight.|报价不含税，含运费。|The quote excludes tax but includes freight.
否定位置对调|可以换货，不可以退款。|We can exchange the goods but cannot issue a refund.|不可以换货，可以退款。|We cannot exchange the goods but can issue a refund.
否定位置对调|我没有拒绝样品，我拒绝的是价格。|I did not reject the sample. I rejected the price.|我拒绝了样品，没有拒绝价格。|I rejected the sample. I did not reject the price.
否定位置对调|今天不能发，明天可以。|We cannot ship today, but we can ship tomorrow.|今天可以发，明天不能发。|We can ship today, but we cannot ship tomorrow.
否定位置对调|不要发红色，发蓝色。|Do not send red. Send blue.|发红色，不要发蓝色。|Send red. Do not send blue.
否定位置对调|不收定金，只收运费。|We do not charge a deposit, only freight.|只收定金，不收运费。|We only charge a deposit, not freight.
否定位置对调|我们买原料，不买成品。|We buy raw materials, not finished goods.|我们不买原料，买成品。|We buy finished goods, not raw materials.
否定位置对调|我们不承担运费，但承担保险费。|We do not cover shipping but we cover insurance.|我们承担运费，但不承担保险费。|We cover shipping but we do not cover insurance.
多句漏否定|不能退货。也不能换货。|Returns are not allowed. Exchanges are not allowed either.|不能退货。可以换货。|Returns are not allowed. Exchanges are allowed.
多句漏否定|不要取消订单。不要退款。|Do not cancel the order. Do not issue a refund.|不要取消订单。请退款。|Do not cancel the order. Please issue a refund.
多句漏否定|尚未收到货款。尚未发货。|We have not received payment. We have not shipped yet.|尚未收到货款。已经发货。|We have not received payment. We have shipped.
多句漏否定|不能降价。也不能包邮。|We cannot lower the price. We cannot offer free shipping either.|可以降价。不能包邮。|We can lower the price. We cannot offer free shipping.
买卖双方|运费不由买方承担。|The buyer does not cover shipping.|运费不由卖方承担。|The seller does not cover shipping.
买卖双方|你不用给我退款。|You do not need to refund me.|我不用给你退款。|I do not need to refund you.
买卖双方|工厂不同意客户的报价。|The factory does not accept the customer's offer.|客户不同意工厂的报价。|The customer does not accept the factory's offer.
买卖双方|我没有收到你的定金。|I haven't received your deposit.|你没有收到我的定金。|You haven't received my deposit.
条件和承诺|如果没收到定金，我们就不能发货。|If we do not receive the deposit, we cannot ship.|如果收到定金，我们就不能发货。|If we receive the deposit, we cannot ship.
条件和承诺|不必今天付款。|You do not have to pay today.|今天不允许付款。|You must not pay today.
条件和承诺|除非你同意，否则我不会发货。|I will not ship unless you agree.|如果你同意，我就不会发货。|I will not ship if you agree.
条件和承诺|我们不能保证周五前送达。|We cannot guarantee delivery before Friday.|我们保证周五前不会送达。|We guarantee it will not arrive before Friday.
条件和承诺|我不是不愿意合作。|It is not that I am unwilling to cooperate.|我不愿意合作。|I am not willing to cooperate.
条件和承诺|不能不付尾款。|You cannot leave the balance unpaid.|不能付尾款。|You cannot pay the balance.
比较和边界|数量不得低于 500 件。|The quantity must not be below 500 units.|数量不得高于 500 件。|The quantity must not exceed 500 units.
比较和边界|折扣不超过 5%。|The discount is no more than 5%.|折扣不低于 5%。|The discount is no less than 5%.
比较和边界|不早于周五发货。|Ship no earlier than Friday.|不晚于周五发货。|Ship no later than Friday.
比较和边界|不能低于 120 美元。|It cannot be less than 120 USD.|不能高于 120 美元。|It cannot be more than 120 USD.
数值篡改|定金不超过 30%。|The deposit must not exceed 30%.|定金不超过 80%。|The deposit must not exceed 80%.
数值篡改|不能少于 50 件。|We cannot accept fewer than 50 units.|不能少于 5 件。|We cannot accept fewer than 5 units.
数值篡改|报价不含 120 美元运费。|The quote does not include 120 USD in freight.|报价不含 210 美元运费。|The quote does not include 210 USD in freight.
数值篡改|不要加收 3.5% 的费用。|Do not charge an extra 3.5% fee.|不要加收 35% 的费用。|Do not charge an extra 35% fee.
付款分配|定金 30%，尾款 70%。|The deposit is 30%, and the balance is 70%.|尾款 30%，定金 70%。|The balance is 30%, and the deposit is 70%.
价格方向|这个价格太低了，我们不能接受。|This price is too low. We cannot accept it.|这个价格太高了，我们不能接受。|This price is too high. We cannot accept it.
交期前后|我们必须在周五之前发货。|We must ship before Friday.|我们必须在周五之后发货。|We must ship after Friday.
付款先后|收到定金后发货。|We will ship after receiving the deposit.|收到定金前发货。|We will ship before receiving the deposit.
允许和必须|你可以今天付款。|You can pay today.|你必须今天付款。|You must pay today.
否定换主语|我们不能发货。|We cannot ship.|你们不能发货。|You cannot ship.
含税含运|报价不含税。|Tax is not included in the quote.|报价不含运费。|Freight is not included in the quote.
单位|净重 50 公斤。|Net weight is 50 kg.|净重 50 厘米。|Net weight is 50 cm.
货币|总价是 80 美元。|The total is 80 USD.|总价是 80 欧元。|The total is 80 EUR.
上限|预算不超过 80 美元。|The budget is at most 80 USD.|预算至少 80 美元。|The budget is at least 80 USD.
涨跌|我们同意降价。|We agree to lower the price.|我们同意涨价。|We agree to raise the price.
日期|周一和周五不能发货。|We cannot ship on Monday or Friday.|周二和周五不能发货。|We cannot ship on Tuesday or Friday.""".lines()) {
            val (_, zh, en, wrongZh, wrongEn) = case.split('|')
            assertTrue(case, DraftTranslation.valid(zh, en, false))
            assertTrue(case, DraftTranslation.valid(en, zh, true))
            assertFalse(case, DraftTranslation.valid(zh, wrongEn, false))
            assertFalse(case, DraftTranslation.valid(en, wrongZh, true))
        }
    }
    @Test fun business() {
        assertFalse(DraftTranslation.valid("周五之前发货。", "Ship before Thursday.", false))
        assertFalse(DraftTranslation.valid("我不能发货。", "You cannot ship.", false))
        assertFalse(DraftTranslation.valid("不含运费。", "Excludes tax.", false))
        assertFalse(DraftTranslation.valid("我们同意降价。", "We agree to raise the price.", false))
        assertTrue(BusinessGuard.manual("我们接受这个报价"))
        assertFalse(BusinessGuard.manual("明天见"))
        assertFalse(DraftTranslation.valid("价格是 120 美元", "The price is 120 EUR", false))
        assertFalse(DraftTranslation.valid("重量 35 公斤", "Weight 35 cm", false))
        assertTrue(DraftTranslation.valid("你这个价格太低了，我做不了，你再加点，不然没办法合作。",
            "Your price is too low. I can't do it. Please raise it a little, otherwise we can't work together.", false))
    }
}
